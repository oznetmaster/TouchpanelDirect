// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RC = TouchpanelDirect.Setup.RoomCommissioning;

namespace TouchpanelDirect.Setup;

internal sealed record MigrationRequest(string Action, int Parent, string? Archive = null, string? Review = null, int[]? Omit = null);
internal sealed record MigrationSummary(string Archive, int Location, int[] Devices, string Room,
    int Children, int Panels, int Sequences, int Matched, string Review, bool Verified, int[] Missing, int[]? Omitted = null);

internal static partial class LiveCommissioning
{
    internal sealed record SavedEvent(int Location, string Name, CommandRef[] Steps);
    internal sealed record Equipment(int Id, int? Location, string? Model, string? Name);
    internal sealed record MigrationFile(string Host, string Pin, string Version, int Parent, int Location,
        string Map, string Setup, Dictionary<int,string?> Rooms, Equipment[] Equipment, SavedEvent[] Events);

    internal static RoomTarget[] Targets(string map) => RoomMap.Parse(map)
        .Select(r => new RoomTarget(r.Location, r.Devices, r.Mode, r.Retained)).ToArray();

    // Native audio commands can target Home's room entity, which is absent from the device inventory.
    internal static bool RoomAudio(CommandRef step) =>
        step.Operation == "native:ToggleMute" && step.Arguments.Count == 0 ||
        NativeVolume(step.Operation) && step.Arguments.Count == 1 &&
            step.Arguments.GetValueOrDefault("ControllerFunction") == "Pulse";

    internal static bool RoomEntity(JsonElement entity, int id, int location) =>
        Id(entity) == id && S(entity, "EntityType") == "Location" &&
        entity.TryGetProperty("LocationId", out var room) && room.TryGetInt32(out int actual) && actual == location;

    internal static bool SupportsBackup(string? version) =>
        version is RC.Version or "0.1.000.0017" or "0.1.000.0020" or "0.1.000.0027" or "1.0.000.0000";

    internal static void CheckMigration(MigrationFile file, string host, string pin,
        Dictionary<int,string?> rooms, DeviceInfo[] devices)
    {
        Require(file.Host == host && file.Pin == pin && SupportsBackup(file.Version),
            "Use the original processor, certificate and matching installer build.");
        var targets = Targets(file.Map);
        Require(targets.Any(r => r.Location == file.Location) && targets.Length == file.Rooms.Count &&
            targets.All(r => file.Rooms.TryGetValue(r.Location, out var name) &&
                rooms.TryGetValue(r.Location, out var live) && name == live),
            "A saved room is missing or renamed. Check the selected Home system.");
        Require(file.Equipment.All(e => devices.Any(d => d.Id == e.Id && d.LocationId == e.Location &&
            d.Model == e.Model && d.Name == e.Name)), "Equipment changed. Review the original targets before migrating.");
        Require(file.Events.Select(e => (e.Location,e.Name)).Distinct().Count() == file.Events.Length &&
            file.Events.All(e => file.Rooms.ContainsKey(e.Location) && e.Steps.Length > 0 &&
                e.Steps.All(s => file.Equipment.Any(d => d.Id == s.Target) ||
                    RoomAudio(s) && !devices.Any(d => d.Id == s.Target))),
            "A sequence has missing or ambiguous targets.");
        if (!string.IsNullOrWhiteSpace(file.Setup) && file.Setup != "[]")
        {
            using var doc = JsonDocument.Parse(file.Setup);
            Require(S(doc.RootElement, "Host") == host && CleanPin(S(doc.RootElement, "Certificate")) == pin,
                "The panel profiles point to a different processor.");
            PlatformReader.Snapshot(file.Map, file.Setup, "", [], rooms);
        }
    }

    internal static MigrationFile DropUnusedSelections(MigrationFile file, int[] missing, int[]? omit)
    {
        if (omit == null || omit.Length == 0)
            return file;
        Require(omit.Distinct().Count() == omit.Length && omit.All(id => missing.Contains(id) &&
            !file.Events.Any(e => e.Name == RoomMap.EventId(id))),
            "Only missing device selections without any programming can be omitted.");
        var rooms = Targets(file.Map).Select(t => t with { Devices = t.Devices.Except(omit).ToArray() });
        return file with { Map = RC.Encode(rooms) };
    }

    internal static int MatchedSteps(SavedEvent saved, string mode, JsonElement? block)
    {
        if (mode == "None")
            return 0;
        Require(mode == "Sequence" && block.HasValue, "An existing action is protected. Review " + saved.Name);
        var steps = Items(block!.Value, "Steps");
        Require(steps.Length == saved.Steps.Length &&
            steps.Select(CommandOf).Zip(saved.Steps, Equivalent).All(match => match),
            "A sequence differs or is incomplete. Inspect " + saved.Name + " before continuing.");
        return steps.Length;
    }

    private static int PanelCount(string setup) => Items(JsonSerializer.Deserialize<JsonElement>(setup), "Rooms")
        .Sum(r => JsonSerializer.Deserialize<JsonElement>(S(r, "Panels")).GetArrayLength());

    // Bound inactivity, not the number of programmed events in a home.
    private static readonly TimeSpan ProgrammingIdleLimit = TimeSpan.FromMinutes(15);

    private sealed class ProgrammingReader(ConfigurationClient home, CancellationTokenSource idle)
    {
        internal async Task<JsonElement> Query(string command, object args)
        {
            var response = await home.ExecuteConfigurationCommandAsync("v2/Programming", "cp.programming:" + command, args, idle.Token)
                ?? throw new ReviewException("Home could not read " + command + ".");
            idle.CancelAfter(ProgrammingIdleLimit);
            return response;
        }

        internal async Task Write(string command, object args)
        {
            await home.ExecuteConfigurationCommandAsync("v2/Programming", "cp.programming:" + command, args, idle.Token);
            idle.CancelAfter(ProgrammingIdleLimit);
        }

        internal async Task<JsonElement> Entity(int location, int id) =>
            (await Query("getProgrammableEntitiesWithEvents", new { locationId = location }))
                .EnumerateArray().Single(e => Id(e) == id);

        internal async Task<JsonElement[]> Events(JsonElement entity) =>
            (await Query("getProgrammableEvents", new { programmableEntities = new[] { entity } }))
                .EnumerateArray().SelectMany(g => Items(g, "Events")).ToArray();

        internal async Task<JsonElement> Block(JsonElement entity, JsonElement ev)
        {
            var trigger = (await Query("getModeTriggers", new { programmableEntity = entity, eventInfo = ev }))
                .EnumerateArray().Single();
            return await Query("getSequenceProgrammingBlock", new { programmableEntity = entity, eventInfo = ev, trigger });
        }

        internal async Task<SavedEvent[]> Capture(int location, int child)
        {
            var saved = new List<SavedEvent>();
            var entity = await Entity(location, child);
            foreach (var ev in await Events(entity))
            {
                if (ProgrammingState(ev) == "Unprogrammed")
                    continue;
                string name = S(ev, "EventSource");
                var mode = await Query("getMode", new { programmableEntity = entity, eventInfo = ev });
                Require(ProgrammingState(ev) == "Complete" && S(mode, "Type") == "Sequence",
                    "Review incomplete or non-sequence programming on " + name);
                var steps = Items(await Block(entity, ev), "Steps").Select(CommandOf).ToArray();
                Require(steps.Length > 0 && steps.All(s => s != null),
                    "Unsupported sequence on " + name + ". Keep the current installation.");
                saved.Add(new(location, name, steps.Cast<CommandRef>().ToArray()));
            }
            return saved.ToArray();
        }

        internal async Task<Dictionary<CommandRef,(JsonElement Entity, object Arguments)>> Resolve(MigrationFile file)
        {
            var result = new Dictionary<CommandRef,(JsonElement Entity, object Arguments)>();
            foreach (var group in file.Events.SelectMany(e => e.Steps).GroupBy(s => s.Target))
            {
                var d = file.Equipment.SingleOrDefault(e => e.Id == group.Key);
                JsonElement entity;
                if (d == null)
                {
                    var rooms = file.Events.Where(e => e.Steps.Any(s => s.Target == group.Key))
                        .Select(e => e.Location).Distinct().ToArray();
                    Require(rooms.Length == 1 && group.All(RoomAudio), "Review the room audio target.");
                    entity = await Entity(rooms[0], group.Key);
                    Require(RoomEntity(entity, group.Key, rooms[0]), "Room audio target changed.");
                }
                else
                    entity = await Entity(d.Location!.Value, d.Id);
                var ops = (await Query("getSequenceOperations", new { programmableEntity = entity, operationType = "Actions" }))
                    .EnumerateArray().Where(o => o.GetProperty("Supported").GetBoolean()).ToDictionary(o => S(o, "Id"));
                foreach (var step in group)
                {
                    Require(ops.TryGetValue(step.Operation, out var op), "An action is no longer available on " + (d?.Name ?? "room audio"));
                    var args = Arguments(op, step.Arguments.TryGetValue("value", out var digit) ? int.Parse(digit) : null,
                        step.Arguments.GetValueOrDefault("id"));
                    Require(args != null && args.Count == step.Arguments.Count &&
                        args.All(p => step.Arguments.GetValueOrDefault(p.Key) == p.Value.ToString()),
                        "The command parameters changed on " + (d?.Name ?? "room audio"));
                    result[step] = (entity, args!.Select(p => new { key = p.Key, value = p.Value }).ToArray());
                }
            }
            return result;
        }
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static object[] Archives(string host, string certificate)
    {
        var pin = CleanPin(certificate);
        if (!System.Text.RegularExpressions.Regex.IsMatch(pin, @"\A[0-9A-F]{64}\z"))
            return [];
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "TouchpanelDirect", "Commissioning", pin);
        if (!Directory.Exists(root))
            return [];
        var list = new List<object>();
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories().OrderByDescending(d => d.CreationTimeUtc))
        {
            if (!Guid.TryParseExact(dir.Name, "N", out _))
                continue;
            string path = Path.Combine(dir.FullName, "migration" + LocalRecords.Extension);
            if (!File.Exists(path))
                continue;
            try
            {
                var file = JsonSerializer.Deserialize<MigrationFile>(LocalRecords.Read(path));
                if (file == null || file.Host != host || file.Pin != pin || !SupportsBackup(file.Version))
                    continue;
                var first = Targets(file.Map).Single(r => r.Location == file.Location);
                list.Add(new { archive = dir.Name, file.Parent, file.Location, room = file.Rooms[file.Location],
                    devices = first.Devices.Where(id => file.Equipment.Any(e => e.Id == id)).ToArray(),
                    saved = dir.CreationTime.ToString("yyyy-MM-dd HH:mm:ss"), rooms = file.Rooms.Count,
                    sequences = file.Events.Length });
            }
            catch (Exception error) when (error is IOException or CryptographicException or JsonException)
            {
                // A damaged record must not prevent a live inventory read.
            }
        }
        return list.ToArray();
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task<MigrationSummary> Migrate(Site site, MigrationRequest request, CancellationToken abort)
    {
        Require(site.EnableCommissioning && request.Parent > 0 && request.Action is "save" or "restore",
            "Select a commissioning-enabled processor.");
        var auth = ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
        Require(!string.IsNullOrWhiteSpace(auth.CertificateSha256) && !string.IsNullOrWhiteSpace(auth.SshFingerprint),
            "Verify the saved certificate and SSH identity first.");
        string pin = CleanPin(auth.CertificateSha256!);
        Require(System.Text.RegularExpressions.Regex.IsMatch(pin, @"\A[0-9A-F]{64}\z"), "Verify the certificate.");
        bool saving = request.Action == "save";
        bool write = !saving && request.Review != null;
        var run = Guid.NewGuid().ToString("N");
        var archive = saving ? run : request.Archive;
        Require(Guid.TryParseExact(archive, "N", out _), "Select a saved migration.");
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "TouchpanelDirect", "Commissioning", pin);
        string path = Path.Combine(root, archive!, "migration" + LocalRecords.Extension);
        var credentials = new NetworkCredential(auth.UserName, auth.Password);
        using var deadline = new CancellationTokenSource(ProgrammingIdleLimit);
        var ct = deadline.Token;
        abort.ThrowIfCancellationRequested();
        using var lease = write || saving ? await ProcessorOperationLease.AcquireAsync(site.Host,
            credentials, auth.SshFingerprint!, run, ct) : null;
        void Save(string dest, object value)
        {
            LocalRecords.Save(dest, JsonSerializer.SerializeToUtf8Bytes(value));
        }
        MigrationFile Load() => JsonSerializer.Deserialize<MigrationFile>(LocalRecords.Read(path))!;
        try
        {
            await using var h = await ConfigurationClient.ConnectAsync(new ProcessorConnectionOptions
                { Host = site.Host, CertificateSha256 = auth.CertificateSha256 }, credentials, ct);
            var reader = new ProgrammingReader(h, deadline);
            int parent = request.Parent;
            var state = await Read(h, parent, ct);
            var device = state.Inventory.Single(d => d.Id == parent);
            PlatformInstall.Empty(state.Inventory.Where(d => d.Id != parent && d.ParentDeviceId != parent));
            int location = device.LocationId!.Value;
            MigrationFile file;
            if (saving)
            {
                Require(state.Children.Length == state.Rooms.Length && state.Rooms.All(r =>
                    state.Children.Any(d => d.ManagedDeviceId == r.Key && d.LocationId == r.Location)),
                    "Finish placing all room children before saving.");
                var events = new List<SavedEvent>();
                foreach (var child in state.Children.OrderBy(d => d.Id))
                    events.AddRange(await reader.Capture(child.LocationId!.Value, child.Id));
                var parents = await reader.Query("getProgrammableEntitiesWithEvents", new { locationId = location });
                if (parents.EnumerateArray().Any(e => Id(e) == parent))
                    Require((await reader.Capture(location, parent)).Length == 0,
                        "The platform itself has programming. Review it separately before migrating.");
                var ids = events.SelectMany(e => e.Steps.Select(s => s.Target))
                    .Concat(state.Rooms.SelectMany(r => r.Devices)).ToHashSet();
                var equipment = state.Inventory.Where(d => ids.Contains(d.Id) && d.Id != parent && d.ParentDeviceId != parent)
                    .Select(d => new Equipment(d.Id, d.LocationId, d.Model, d.Name)).ToArray();
                file = new(site.Host, pin, RC.Version, parent, location, state.Map, state.Setup,
                    state.Rooms.ToDictionary(r => r.Location, r => state.Names[r.Location]), equipment, events.ToArray());
            }
            else
                file = Load();

            CheckMigration(file, site.Host, pin, state.Names, state.Inventory);
            var targets = Targets(file.Map);
            var first = targets.Single(t => t.Location == file.Location);
            var missing = targets.SelectMany(r => r.Devices).Distinct()
                .Except(file.Equipment.Select(e => e.Id)).ToArray();
            Require(!missing.Any(id => state.Inventory.Any(d => d.Id == id)),
                "A previously missing device ID is now assigned. Review the saved events.");
            if (!saving)
            {
                // Resume an explicitly filtered restore after a lost browser connection.
                // A new single-room installation always requires a fresh choice.
                int[]? omit = request.Omit;
                if (omit == null && (state.Children.Length > 1 || state.Map == file.Map ||
                    !string.IsNullOrWhiteSpace(state.Setup) && state.Setup != "[]"))
                    omit = missing.Except(state.Rooms.SelectMany(t => t.Devices)).ToArray();
                file = DropUnusedSelections(file, missing, omit);
                targets = Targets(file.Map);
                first = targets.Single(t => t.Location == file.Location);
            }
            var ops = await reader.Resolve(file);
            bool panels = !string.IsNullOrWhiteSpace(file.Setup) && file.Setup != "[]";
            int count = panels ? PanelCount(file.Setup) : 0;
            string review = Fingerprint(new { archive, parent, state.Revision, file });
            MigrationSummary Summary(int matched, bool verified) => new(archive!, file.Location,
                first.Devices.Except(missing).ToArray(), file.Rooms[file.Location]!, targets.Length,
                count, file.Events.Length, matched, review, verified, missing,
                missing.Except(targets.SelectMany(t => t.Devices)).ToArray());
            if (saving)
            {
                Require((await Read(h, parent, ct)).Revision == state.Revision, "Home changed during export. Save again.");
                Save(path, file);
                Require(Fingerprint(Load()) == Fingerprint(file), "The saved archive failed verification.");
                return Summary(file.Events.Length, true);
            }

            Require(parent != file.Parent && location == file.Location, "Select the newly installed platform in the original first room.");
            bool configured = state.Map == file.Map && state.Setup == file.Setup;
            if (!configured)
            {
                Require(state.Children.Length == 1 && state.Children[0].LocationId == location &&
                    (string.IsNullOrWhiteSpace(state.Setup) || state.Setup == "[]") &&
                    state.Map == RC.Encode([new(location, first.Devices.Except(missing).ToArray(), RoomMap.BASIC)]),
                    "Start with the saved first room and its available device events. Existing settings are protected.");
                Require((await reader.Capture(location, state.Children[0].Id)).Length == 0,
                    "The first child already has programming. Keep its settings and inspect it.");
            }
            Require(!panels || site.NoWeather || !string.IsNullOrWhiteSpace(site.WeatherKeyFile) && File.Exists(site.WeatherKeyFile),
                "Select the original weather key or disable weather explicitly.");
            if (!write)
                return Summary(0, false);
            Require(review == request.Review, "The installation changed. Review again.");
            abort.ThrowIfCancellationRequested();
            var dir = Path.Combine(root, run);
            Save(Path.Combine(dir, "migration-before" + LocalRecords.Extension), new { archive, parent, state.Map, state.Setup, state.Revision });
            if (!configured)
            {
                var settings = new Dictionary<string,string> { ["RoomMap"] = file.Map };
                if (panels)
                {
                    var token = state.Inventory.SelectMany(d => d.PropertyValues.Values)
                        .Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("WebApiSettings", out _))
                        .Select(v => v.GetProperty("WebApiSettings").GetProperty("AuthenticationToken").GetString())
                        .Distinct().SingleOrDefault();
                    Require(!string.IsNullOrWhiteSpace(token), "The Home Web API credential is unavailable.");
                    settings["PanelSetup"] = file.Setup;
                    settings["WebToken"] = token!;
                    if (!string.IsNullOrEmpty(site.WeatherKeyFile))
                        settings["WeatherKey"] = File.ReadAllText(site.WeatherKeyFile).Trim();
                }
                const string prefix = "cp.driverConfiguration:";
                var step = await h.ExecuteDeviceCommandAsync(parent, prefix + "getFirstConfigurationStep",
                    new { isReconfiguring = false }, ct);
                Require(step?.GetProperty("Id").ToString() == "Settings" &&
                    (await Read(h, parent, ct)).Revision == state.Revision &&
                    (await reader.Capture(location, state.Children[0].Id)).Length == 0, "Refresh before restoring the setup.");
                var response = await h.ExecuteDeviceCommandAsync(parent, prefix + "applyConfigurationStep",
                    new { stepId = "Settings", configurationItemValues = settings, isReconfiguring = false }, ct);
                Require(response is null || response.Value.ValueKind == JsonValueKind.Null ||
                    response.Value.GetArrayLength() == 0, "The platform rejected the saved configuration.");
                state = await Read(h, parent, ct);
                Require(state.Map == file.Map && state.Setup == file.Setup, "Check the settings readback.");
            }

            await RC.ExpandAsync(h, parent, targets, targets, ct);
            foreach (var room in targets)
                await RC.EnsureAsync(h, parent, room.Location, Path.Combine(root, "children"), ct);
            state = await Read(h, parent, ct);
            Require(state.Children.Length == targets.Length && state.Setup == file.Setup && state.Map == file.Map,
                "Verify the restored child list before continuing.");
            var pending = new List<(SavedEvent Saved, JsonElement Entity, JsonElement Event)>();
            foreach (var group in file.Events.GroupBy(e => e.Location))
            {
                var child = state.Children.Single(d => d.LocationId == group.Key);
                var entity = await reader.Entity(group.Key, child.Id);
                var events = (await reader.Events(entity)).ToLookup(e => S(e, "EventSource"));
                foreach (var saved in group)
                {
                    Require(events[saved.Name].Count() == 1, "Check visibility of " + saved.Name);
                    var ev = events[saved.Name].Single();
                    var current = await reader.Query("getMode", new { programmableEntity = entity, eventInfo = ev });
                    string mode = S(current, "Type");
                    if (MatchedSteps(saved, mode, mode == "Sequence" ? await reader.Block(entity, ev) : null) == 0)
                        pending.Add((saved, entity, ev));
                }
            }
            foreach (var (saved, entity, ev) in pending)
            {
                var context = new { programmableEntity = entity, eventInfo = ev };
                var seq = (await reader.Query("getAvailableModes", context)).EnumerateArray().Single(m => S(m, "Type") == "Sequence");
                Require(S(await reader.Query("getMode", context), "Type") == "None", "Event changed. Review " + saved.Name);
                await reader.Write("setMode", new { programmableEntity = entity, eventInfo = ev, mode = seq });
                var block = await reader.Block(entity, ev);
                Require(Items(block, "Steps").Length == 0, "A sequence already exists. Review " + saved.Name);
                for (int i = 0; i < saved.Steps.Length; i++)
                {
                    var step = saved.Steps[i];
                    var resolved = ops[step];
                    await reader.Write("createSequenceCommandStep", new { programmingBlockId = Id(block), position = i,
                        programmableEntity = resolved.Entity, operationId = step.Operation, operationArguments = resolved.Arguments });
                }
                MatchedSteps(saved, "Sequence", await reader.Block(entity, ev));
            }
            foreach (var child in state.Children)
            {
                var saved = file.Events.Where(e => e.Location == child.LocationId).ToArray();
                var actual = await reader.Capture(child.LocationId!.Value, child.Id);
                Require(actual.Length == saved.Length && saved.All(e => actual.Any(a => e.Name == a.Name &&
                    a.Steps.Length == e.Steps.Length && e.Steps.Zip(a.Steps, Equivalent).All(ok => ok))),
                    "Review the final programming for room " + child.LocationId);
                var references = saved.Where(e => e.Steps.Length == 1 && e.Name.StartsWith("control", StringComparison.Ordinal))
                    .ToDictionary(e => e.Name, e => e.Steps.Single());
                Save(Path.Combine(dir + "-" + child.Id, "approved" + LocalRecords.Extension),
                    new ReferenceSet(parent, child.LocationId!.Value, child.Id, references));
            }
            Require((await Read(h, parent, ct)).Revision == state.Revision, "Settings changed during programming.");
            return Summary(file.Events.Length, true);
        }
        finally
        {
            if (lease != null)
            {
                using var release = new CancellationTokenSource(20000);
                await lease.ReleaseAsync(release.Token);
            }
        }
    }
}
