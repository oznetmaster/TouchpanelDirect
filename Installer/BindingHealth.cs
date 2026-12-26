// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using CrestronHomeDevTools;

namespace TouchpanelDirect.Setup;

internal static partial class LiveCommissioning
{
    internal sealed record CommandRef(int Target, string Operation, Dictionary<string, string> Arguments);
    internal sealed record HealthRow(string Event, string Status, CommandRef? Expected, CommandRef?[] Current);
    internal sealed record SequenceState(string Mode, JsonElement? Trigger = null, JsonElement? Block = null);
    private sealed record ReferenceSet(int Parent, int Location, int Child, Dictionary<string, CommandRef> Commands);

    // Persist semantic identity only. Home renumbers blocks and steps across restarts.
    internal static bool NativeVolume(string operation) =>
        operation is "native:VolumeUp" or "native:VolumeDown";

    internal static CommandRef? CommandOf(JsonElement step)
    {
        if (step.ValueKind != JsonValueKind.Object || !step.TryGetProperty("Type", out var type) ||
            type.ToString() != "Command" || !step.TryGetProperty("Target", out var target) ||
            target.ValueKind != JsonValueKind.Object || !target.TryGetProperty("Id", out var id) ||
            !id.TryGetInt32(out int device) || device <= 0 ||
            !step.TryGetProperty("Operation", out var op) || op.ValueKind != JsonValueKind.Object ||
            !op.TryGetProperty("Id", out var name) || !step.TryGetProperty("Arguments", out var args) ||
            args.ValueKind != JsonValueKind.Array)
            return null;

        var values = new Dictionary<string, string>();
        foreach (var p in args.EnumerateArray())
        {
            // Only expose the installer’s known app, keypad and button arguments.
            string key = S(p, "Key");
            string value = S(p, "Value");
            if (!(key == "action" && value == "Pulse" ||
                key == "ControllerFunction" && value == "Pulse" && NativeVolume(name.ToString()) && args.GetArrayLength() == 1 ||
                key == "id" && name.ToString() == "launchApplication" && ValidApp(value) ||
                key == "value" && value.Length == 1 && char.IsAsciiDigit(value[0])) ||
                !values.TryAdd(key, value))
                return null;
        }
        return new(device, name.ToString(), values);
    }

    internal static bool Equivalent(CommandRef? a, CommandRef? b) =>
        a != null && b != null && a.Target == b.Target && a.Operation == b.Operation &&
        a.Arguments.Count == b.Arguments.Count &&
        a.Arguments.All(p => b.Arguments.TryGetValue(p.Key, out var value) && p.Value == value);

    internal static HealthRow InspectBinding(string name, CommandRef? expected, SequenceState state)
    {
        var current = state.Block is JsonElement block ? Items(block, "Steps").Select(CommandOf).ToArray() : [];
        int matches = current.Count(step => Equivalent(step, expected));
        string status = (state.Mode, expected) switch
        {
            ("Hidden", _) => "Hidden",
            ("None", null) => "Unused",
            ("None", _) => "Missing",
            ("Sequence", null) when current.Length == 1 && current[0] != null => "Untracked",
            ("Sequence", null) when current.Length == 0 => "Unused",
            ("Sequence", null) => "Unknown",
            ("Sequence", _) when current.Length == 0 => "Missing",
            ("Sequence", _) when matches > 1 => "Duplicate",
            ("Sequence", _) when matches == 1 && current.Length == 1 => "Matched",
            ("Sequence", _) when matches == 1 && Equivalent(current[0], expected) => "Extras",
            ("Sequence", _) when matches == 1 => "Moved",
            ("Sequence", _) when current.Any(x => x == null) => "Complex",
            ("Sequence", _) when current.Length == 1 => "Changed",
            ("Sequence", _) => "Ambiguous",
            (_, null) => "Unknown",
            _ => "Complex"
        };
        return new(name, status, expected, current);
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static Dictionary<string, CommandRef> References(string root, Change c)
    {
        var result = new Dictionary<string, CommandRef>(StringComparer.Ordinal);
        if (!Directory.Exists(root))
            return result;

        static JsonElement Load(string path) => JsonSerializer.Deserialize<JsonElement>(
            LocalRecords.Read(path));

        // Reuse only successful per-command readbacks. An interrupted add may have no receipt.
        foreach (var run in new DirectoryInfo(root).EnumerateDirectories().OrderBy(d => d.CreationTimeUtc))
        {
            string path = Path.Combine(run.FullName, "actions-before" + LocalRecords.Extension);
            if (File.Exists(path))
            {
                var request = Load(path);
                if (request.GetProperty("Parent").GetInt32() != c.Parent ||
                    request.GetProperty("Location").GetInt32() != c.Location ||
                    request.GetProperty("Child").GetInt32() != c.Child)
                    continue;
                foreach (var receipt in run.EnumerateFiles("verified-*" + LocalRecords.Extension))
                {
                    var record = Load(receipt.FullName);
                    var row = record.GetProperty("row").Deserialize<Assignment>()!;
                    var block = record.GetProperty("readback");
                    var cmd = CommandOf(Items(block, "Steps").Single());
                    Require(cmd != null && row.Target == cmd.Target && row.Operation == cmd.Operation &&
                        row.Digit?.ToString() == cmd.Arguments.GetValueOrDefault("value") &&
                        row.AppId == cmd.Arguments.GetValueOrDefault("id"),
                        "The saved command differs from its receipt. Check the commissioning records.");
                    result[row.Event] = cmd!;
                }
            }
            string approved = Path.Combine(run.FullName, "approved" + LocalRecords.Extension);
            if (!File.Exists(approved))
                continue;
            var saved = Load(approved).Deserialize<ReferenceSet>()!;
            if (saved.Parent == c.Parent && saved.Child == c.Child && saved.Location == c.Location)
                foreach (var p in saved.Commands)
                    result.TryAdd(p.Key, p.Value);
        }
        return result;
    }

    internal static string Fingerprint(object data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    internal static bool RestoreAllowed(HealthRow row, int replace) =>
        row.Expected != null && (row.Status == "Missing" && replace == 0 ||
            row.Status is "Changed" or "Ambiguous" && replace >= 0 && replace <= row.Current.Length);

    // 0 means insert only. A nonzero value names one reviewed step, starting at 1.
    internal static bool Restored(HealthRow row, int replace, SequenceState prior, SequenceState after)
    {
        if (!RestoreAllowed(row, replace) || after.Mode != "Sequence" || after.Block == null)
            return false;
        var steps = Items(after.Block.Value, "Steps");
        if (steps.Length == 0 || !Equivalent(CommandOf(steps[0]), row.Expected))
            return false;
        if (prior.Trigger.HasValue && (!after.Trigger.HasValue ||
            !JsonElement.DeepEquals(prior.Trigger.Value, after.Trigger.Value)))
            return false;
        if (prior.Block == null)
            return steps.Length == 1;

        var existing = Items(prior.Block.Value, "Steps").Where((_, i) => i + 1 != replace).ToArray();
        return Id(prior.Block.Value) == Id(after.Block.Value) && steps.Length == existing.Length + 1 &&
            existing.Select((s, i) => JsonElement.DeepEquals(s, steps[i + 1])).All(x => x);
    }

    // Never clear an occupied sequence. Verify insertion before removing the one reviewed step.
    internal static async Task<SequenceState> Repair(HealthRow row, int replace, SequenceState prior,
        Func<Task<SequenceState>> read, Func<Task> enable, Func<int, Task> insert,
        Func<int, int, Task> remove, string run)
    {
        Require(RestoreAllowed(row, replace), "Select a reviewed repair.");
        string stop = "Check " + row.Event + " again before continuing. Record " + run;
        var current = await read();
        Require(Fingerprint(current) == Fingerprint(prior), "Programming changed. " + stop);
        if (current.Mode == "None")
        {
            await enable();
            current = await read();
            Require(current.Mode == "Sequence" && current.Block.HasValue &&
                Items(current.Block.Value, "Steps").Length == 0, stop);
        }
        var block = current.Block!.Value;
        var steps = Items(block, "Steps");
        Require(steps.Length == row.Current.Length && steps.All(s => CommandOf(s) != null), stop);
        int removeId = replace > 0 ? Id(steps[replace - 1]) : 0;
        Require(replace == 0 || removeId > 0 && steps.Count(s => Id(s) == removeId) == 1, stop);
        await insert(Id(block));
        var inserted = await read();
        Require(Restored(row, 0, current, inserted), "Insertion was not confirmed. " + stop);
        if (replace == 0)
            return inserted;

        Require(Id(Items(inserted.Block!.Value, "Steps")[0]) != removeId, stop);
        await remove(Id(block), removeId);
        var after = await read();
        Require(Restored(row, replace, current, after), "Replacement was not confirmed. " + stop);
        return after;
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static async Task<object> CheckBindings(ConfigurationClient home, State state, Change c,
        string dir, string run, CancellationToken token)
    {
        Require(state.Children.Any(d => d.Id == c.Child && d.LocationId == c.Location &&
            d.ManagedDeviceId == "room" + c.Location), "Refresh the room and review its identity.");
        var references = References(Path.GetDirectoryName(dir)!, c);
        var (entity, events) = await ProgrammingEvents(home, c.Location, c.Child, token);
        var routes = Routes(Profiles(state.Setup, c.Location), events.Keys.ToHashSet());
        var rows = new List<HealthRow>();
        var snapshots = new SortedDictionary<string, SequenceState>(StringComparer.Ordinal);
        var devices = new Dictionary<int, JsonElement>();
        var actions = new Dictionary<int, Dictionary<string, JsonElement>>();
        var parameters = new SortedDictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);

        async Task<JsonElement> ReadCommand(string cmd, object args) =>
            await home.ExecuteConfigurationCommandAsync("v2/Programming", "cp.programming:" + cmd, args, token)
                ?? throw new ReviewException("Home could not read " + cmd + ". Check again.");
        async Task Write(string cmd, object args) =>
            await home.ExecuteConfigurationCommandAsync("v2/Programming", "cp.programming:" + cmd, args, token);

        async Task<SequenceState> ReadEvent(JsonElement ev)
        {
            var context = new { programmableEntity = entity, eventInfo = ev };
            string mode = S(await ReadCommand("getMode", context), "Type");
            if (mode != "Sequence")
                return new(mode);
            var triggers = (await ReadCommand("getModeTriggers", context)).EnumerateArray().ToArray();
            if (triggers.Length != 1)
                return new("Multiple triggers");
            var trigger = triggers[0];
            var block = await ReadCommand("getSequenceProgrammingBlock", new
            {
                programmableEntity = entity, eventInfo = ev, trigger
            });
            return new(mode, trigger, block);
        }

        async Task<bool> Supported(string name, CommandRef command)
        {
            int target = command.Target;
            var device = state.Inventory.SingleOrDefault(d => d.Id == target && d.Id != c.Parent &&
                d.ParentDeviceId != c.Parent);
            if (device?.LocationId is not int location)
                return false;
            if (!actions.ContainsKey(target))
            {
                var list = await ReadCommand("getProgrammableEntitiesWithEvents", new { locationId = location });
                var item = list.EnumerateArray().SingleOrDefault(e => Id(e) == target);
                if (item.ValueKind != JsonValueKind.Object)
                    return false;
                devices[target] = item;
                var commands = await ReadCommand("getSequenceOperations", new
                {
                    programmableEntity = item, operationType = "Actions"
                });
                actions[target] = commands.EnumerateArray().Where(x => x.GetProperty("Supported").GetBoolean())
                    .ToDictionary(x => S(x, "Id"));
            }
            if (!actions[target].TryGetValue(command.Operation, out var op))
                return false;
            int? digit = command.Arguments.TryGetValue("value", out var key) ? key[0] - '0' : null;
            var args = Arguments(op, digit, command.Arguments.GetValueOrDefault("id"));
            if (args == null || args.Count != command.Arguments.Count ||
                args.Any(p => p.Value.ToString() != command.Arguments.GetValueOrDefault(p.Key)))
                return false;
            parameters[name] = args;
            return true;
        }

        foreach (var name in references.Keys.Union(events.Keys).Order(StringComparer.Ordinal))
        {
            var expected = references.GetValueOrDefault(name);
            bool visible = events.TryGetValue(name, out var ev);
            if (expected == null && ProgrammingState(ev) == "Unprogrammed")
                continue;
            var snapshot = visible ? await ReadEvent(ev) : new SequenceState("Hidden");
            snapshots[name] = snapshot;
            var row = InspectBinding(name, expected, snapshot);
            var candidate = expected ?? row.Current.FirstOrDefault();
            if (visible && candidate != null && (expected != null || row.Status == "Untracked"))
            {
                bool mapped = routes.Any(r => r.Event == name && Options(r.Key).Contains(candidate.Operation) &&
                    (candidate.Operation != "launchApplication" || r.Key == "App." + candidate.Arguments.GetValueOrDefault("id")) &&
                    (candidate.Operation != "numericKeypad:number" ||
                     r.Key == "Digit" + candidate.Arguments.GetValueOrDefault("value")));
                if (!mapped || !await Supported(name, candidate))
                    row = row with { Status = expected == null ? "Unknown" : "Unavailable" };
                else if (snapshot.Mode == "Sequence" && ProgrammingState(ev) != "Complete" && row.Current.Length > 0)
                    row = row with { Status = "Complex" };
            }
            rows.Add(row);
        }

        var review = Fingerprint(new { c.Parent, c.Location, c.Child, c.Revision, rows, snapshots, parameters });
        if (c.Action == "checkBindings")
            return new { review, rows };

        var selection = c.Actions ?? throw new ReviewException("Check the room first.");
        Require(selection.Review == review, "Programming changed. Check the room again before continuing.");
        var chosen = selection.Add ?? [];
        var replace = selection.Replace ?? [];
        var selected = rows.Where(x => chosen.Contains(x.Event)).ToArray();
        Require(chosen.Length > 0 && selected.Length == chosen.Length && replace.Keys.All(chosen.Contains),
            "Review the selected buttons again.");

        void Save(string file, object data)
        {
            Directory.CreateDirectory(dir);
            LocalRecords.Save(Path.Combine(dir, file + LocalRecords.Extension), JsonSerializer.SerializeToUtf8Bytes(data));
        }

        if (c.Action == "rememberBindings")
        {
            Require(replace.Count == 0 && selected.All(r => r.Status == "Untracked"),
                "Only unrecorded, single commands can be saved as references.");
            Save("approved", new ReferenceSet(c.Parent, c.Location, c.Child,
                selected.ToDictionary(r => r.Event, r => r.Current.Single()!)));
            return new { verified = true, run, child = c.Child, location = c.Location, remembered = selected.Length };
        }

        Require(c.Action == "restoreBindings" && selected.All(r => r.Expected != null &&
            RestoreAllowed(r, replace.GetValueOrDefault(r.Event)) && parameters.ContainsKey(r.Event)),
            "Select only reviewed repairs. Complex sequences need manual review.");
        Require((await Read(home, c.Parent, token)).Revision == c.Revision, "Room changed. Check again.");
        Save("bindings-before", new { c.Parent, c.Location, c.Child, selected, replace, snapshots });
        int restored = 0;
        foreach (var row in selected)
        {
            string name = row.Event;
            var command = row.Expected!;
            var ev = events[name];
            var before = snapshots[name];
            var context = new { programmableEntity = entity, eventInfo = ev };
            var modes = (await ReadCommand("getAvailableModes", context)).EnumerateArray().ToArray();
            var sequence = modes.Single(x => S(x, "Type") == "Sequence");
            int position = replace.GetValueOrDefault(name);
            var after = await Repair(row, position, before, () => ReadEvent(ev),
                () => Write("setMode", new { programmableEntity = entity, eventInfo = ev, mode = sequence }),
                id => Write("createSequenceCommandStep", new
                {
                    programmingBlockId = id, position = 0,
                    programmableEntity = devices[command.Target], operationId = command.Operation,
                    operationArguments = parameters[name].Select(p => new { key = p.Key, value = p.Value }).ToArray()
                }),
                (id, step) => Write("deleteSequenceStep", new { programmingBlockId = id, stepId = step }),
                run);
            Save("restored-" + (++restored), new { name, after });
        }
        return new { verified = true, run, child = c.Child, location = c.Location, restored };
    }
}

