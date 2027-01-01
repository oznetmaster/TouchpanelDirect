// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Globalization;
using System.Text.Json;
using CrestronHomeDevTools;

namespace TouchpanelDirect.Setup;

// The caller supplies an authenticated ConfigurationClient,
// a processor-scoped private journal root and the exclusive DevTools processor lease.
internal sealed record RoomTarget(int Location, IReadOnlyList<int> Devices, string Mode = RoomMap.LEGACY, string Retained = "")
{
    public string Key => "room" + Location.ToString(CultureInfo.InvariantCulture);
}

internal static class RoomCommissioning
{
    internal const string ParentModel = "Touchpanel Direct";
    internal const string ChildModel = "Touchpanel Direct Room";
    internal const string Version = "1.1.000.0151";

    // 4.012 supplies only the standard list. Keep the stronger model check whenever
    // Home advertises it. Commissioning also verifies the installed model and room.
    internal static HashSet<string> RoomKeys(DeviceInfo parent)
    {
        const string extended = "cp.platformController:managedDevicesExtended";
        bool hasExtended = parent.PropertyValues.TryGetValue(extended, out var entries);
        if (!hasExtended)
            parent.PropertyValues.TryGetValue("platform:managedDevices", out entries);
        if (parent.Model != ParentModel || entries.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Missing room catalogue.");

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in entries.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("Id", out var id) ||
                id.ValueKind != JsonValueKind.String || id.GetString() is not string key ||
                !key.StartsWith("room", StringComparison.Ordinal) ||
                !int.TryParse(key.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int room) ||
                room < 1 || key != "room" + room.ToString(CultureInfo.InvariantCulture) || !keys.Add(key))
                throw new InvalidDataException("Invalid or duplicate room identity.");

            if (item.TryGetProperty("Model", out var model))
            {
                if (model.ValueKind != JsonValueKind.String || model.GetString() != ChildModel)
                    throw new InvalidDataException("Unexpected room model.");
            }
            else if (hasExtended || !item.TryGetProperty("Name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != "Touchpanel " + key[4..] ||
                !item.TryGetProperty("SerialNumber", out var serial) ||
                serial.ValueKind != JsonValueKind.String || serial.GetString() != key)
            {
                throw new InvalidDataException("Unconfirmed room name or serial number.");
            }
        }
        return keys;
    }

    private static async Task<HashSet<string>> AdvertisedRooms(ConfigurationClient home, int parent, CancellationToken ct)
    {
        var device = await home.GetDeviceAsync(parent, ct);
        if (device?.Id != parent)
            throw new InvalidDataException("The platform changed.");
        return RoomKeys(device);
    }

    internal static string Encode(IEnumerable<RoomTarget> rooms)
    {
        var targets = rooms.OrderBy(r => r.Location).ToArray();
        if (targets.Length == 0 || targets.Select(t => t.Location).Distinct().Count() != targets.Length ||
            targets.Any(r => r.Location <= 0 || r.Mode is not (RoomMap.LEGACY or RoomMap.BASIC or RoomMap.ADVANCED) || r.Devices.Any(d => d <= 0) ||
                             r.Devices.Count != r.Devices.Distinct().Count()))
            throw new ArgumentException("Room map needs unique positive location and device IDs.");
        return string.Join(";", targets.Select(t => t.Location.ToString(CultureInfo.InvariantCulture) + ":" +
            string.Join(",", t.Devices.Order().Select(d => d.ToString(CultureInfo.InvariantCulture))) +
            (t.Mode == RoomMap.LEGACY ? "" : ":" + t.Mode + (t.Retained.Length == 0 ? "" : "+" + t.Retained))));
    }

    // Home 4.013 can substitute the child's numeric ID after wizard reconfiguration. Accept
    // that representation only for an existing receipt and one advertised key.
    internal static bool SelfIdMatches(DeviceInfo child, int location) =>
        child.ManagedDeviceId == child.Id.ToString(CultureInfo.InvariantCulture) &&
        child.LocationId == location &&
        child.PropertyValues.TryGetValue("homeLocationId", out var declared) &&
        declared.ToString() == location.ToString(CultureInfo.InvariantCulture) &&
        child.PropertyValues.TryGetValue("cp.driverConfiguration:driverLoadingStatus", out var status) &&
        status.ToString() == "Loaded" &&
        child.PropertyValues.TryGetValue("cp.driverConfiguration:isConfigured", out var configured) &&
        configured.ValueKind == System.Text.Json.JsonValueKind.True;

    // Keep the descriptor catalogue separate from installed Home instances. The
    // reconfiguration wizard can unload the installed children on Home 4.013.
    // A flat write expands the catalogue without touching the existing controllers.
    internal static async Task<bool> ExpandAsync(ConfigurationClient home,int parent,
        IReadOnlyList<RoomTarget> original,IReadOnlyList<RoomTarget> desired,CancellationToken ct=default,
        Func<string,CancellationToken,Task>? applySettings=null)
    {
        string old=Encode(original), next=Encode(desired);
        if(parent<=0 || original.Any(t=>!desired.Any(n=>n.Location==t.Location && n.Mode==t.Mode && n.Retained==t.Retained &&
            n.Devices.Order().SequenceEqual(t.Devices.Order()))))
            throw new InvalidOperationException("Changing a room's events or deleting a descriptor requires migration.");
        var rooms=await home.GetLocationsAsync(ct);
        if(desired.Any(t=>rooms.Count(x=>x.Id==t.Location && x.Category=="Room")!=1))
            throw new InvalidOperationException("Unknown Home room.");
        const string command="cp.driverConfiguration:applyConfiguration";
        async Task<string> Current()
        {
            var info=await DriverConfigurationInspection.GetAsync(home,parent,ct);
            if(info.Model!=ParentModel || !System.Version.TryParse(info.Version,out var build) ||
                build!=System.Version.Parse(Version) || info.IsConfigured!=true)
                throw new InvalidDataException("Unexpected platform or configuration.");
            return info.Items.Single(x=>x.Id=="RoomMap").CurrentValue?.GetString()
                ?? throw new InvalidDataException("No current room map.");
        }
        async Task<bool> Matches(IReadOnlyList<RoomTarget> list)
        {
            var keys = await AdvertisedRooms(home, parent, ct);
            return keys.Count == list.Count && list.All(t => keys.Contains(t.Key));
        }
        var inventory=await home.GetDevicesAsync(ct);
        if(!inventory.Single(x=>x.Id==parent).Commands.Contains(command))
            throw new InvalidOperationException("Direct configuration unavailable.");
        static bool Ready(DeviceInfo d)=>d.PropertyValues.TryGetValue("cp.driverConfiguration:driverLoadingStatus",out var s)
            && s.ToString()=="Loaded" && new[]{"readyIndicator:isReady","onlineIndicator:isOnline","cp.driverConfiguration:isConfigured"}
                .All(k=>d.PropertyValues.TryGetValue(k,out var value)&&value.ValueKind==JsonValueKind.True);
        var siblings=inventory.Where(d=>d.ParentDeviceId==parent).ToArray();
        var current=await Current();
        if(current!=old && current!=next)throw new InvalidDataException("Room map changed since review.");
        var known=current==next?desired:original;
        if(!await Matches(known) || siblings.Select(d=>d.LocationId).Distinct().Count()!=siblings.Length ||
           siblings.Any(d=>d.Model!=ChildModel || !Ready(d) || !known.Any(t=>t.Location==d.LocationId&&t.Key==d.ManagedDeviceId)))
            throw new InvalidDataException("Resolve existing child identities before expanding.");
        if(current==next)return false;
        if(applySettings!=null)await applySettings(next,ct);
        else {
        var result=await home.ExecuteDeviceCommandAsync(parent,command,new {
            configurationItemValues=new{RoomMap=next},isoCulture="en-GB"},ct);
        if(result is { ValueKind:not JsonValueKind.Null } &&
           (result.Value.ValueKind!=JsonValueKind.Array || result.Value.GetArrayLength()!=0))
            throw new InvalidOperationException("Home rejected the room map. Inspect the parent.");
        }
        for(int i=0;i<12;i++){
            await Task.Delay(250,ct);
            var after=(await home.GetDevicesAsync(ct)).Where(x=>x.ParentDeviceId==parent).ToArray();
            if(after.Length!=siblings.Length || siblings.Any(s=>!after.Any(x=>x.Id==s.Id &&
                x.Model==s.Model && x.ManagedDeviceId==s.ManagedDeviceId && x.LocationId==s.LocationId && Ready(x))))
                throw new InvalidDataException("Child changed during expansion. Inspect before further placement.");
            if(await Current()==next && await Matches(desired))return true;
        }
        throw new InvalidDataException("Unconfirmed expansion. Inspect the map before continuing.");
    }

    // Keep the original release-specific journals immutable. For a known in-place
    // upgrade, verify the original creation evidence and require both live versions.
    static bool CompatibleRequest(ManagedDeviceRequest saved,ManagedDeviceRequest expected) =>
        saved==expected || ((saved.ParentVersion is "0.1.000.0002" or "0.1.000.0003" or "0.1.000.0004" or "0.1.000.0005" or "0.1.000.0006" or "0.1.000.0007" or "0.1.000.0008" or "0.1.000.0009" or "0.1.000.0010" or "0.1.000.0011" or "0.1.000.0012" or "0.1.000.0013" or "0.1.000.0015" or "0.1.000.0016" or "0.1.000.0017" or "0.1.000.0018" or "0.1.000.0019" or "0.1.000.0020" or "0.1.000.0021" or "0.1.000.0022" or "0.1.000.0023" or "0.1.000.0024" or "0.1.000.0025" or "0.1.000.0026" or "0.1.000.0027" or "1.0.000.0000") &&
            (saved with {ParentVersion=expected.ParentVersion})==expected);

    static ManagedDeviceResult ObserveUpgrade(string journal,ManagedDeviceRequest saved,ManagedDeviceResult receipt,
        IEnumerable<DeviceInfo> inventory)
    {
        static string P(DeviceInfo d,string key)=>d.PropertyValues.TryGetValue(key,out var v)?v.ToString():"";
        static bool Current(DeviceInfo d)=>System.Version.TryParse(P(d,"cp.driverInformation:version"),out var v)&&
            v==System.Version.Parse(Version)&&P(d,"cp.driverConfiguration:driverLoadingStatus")=="Loaded"&&
            P(d,"cp.driverConfiguration:isConfigured")=="True"&&P(d,"onlineIndicator:isOnline")=="True"&&
            P(d,"readyIndicator:isReady")=="True";
        int id=receipt.DeviceId;
        var created=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(journal,"created-child.json")));
        var response=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(journal,"commission-response.json"))).GetProperty("Response");
        var original=JsonSerializer.SerializeToElement(new{DeviceId=id,saved.ParentId,saved.Name,saved.ChildModel,saved.ParentVersion,saved.LocationId});
        var parent=inventory.SingleOrDefault(d=>d.Id==saved.ParentId);
        var child=inventory.SingleOrDefault(d=>d.Id==id);
        if(id<=0||id==saved.ParentId||!JsonElement.DeepEquals(original,created)||
            response.GetProperty("Id").GetInt32()!=id||response.GetProperty("CommissioningResult").GetString()!="Success"||
            parent?.Model!=ParentModel||!Current(parent)||child?.Model!=ChildModel||!Current(child)||
            child.ParentDeviceId!=saved.ParentId||child.LocationId!=saved.LocationId||child.Name!=saved.Name||
            child.ManagedDeviceId!=saved.ManagedDeviceId||
            P(child,"homeLocationId")!=saved.LocationId.ToString(CultureInfo.InvariantCulture))
            throw new InvalidDataException("Room identities or versions differ after update.");
        return new ManagedDeviceResult(id,"Ready");
    }

    // Retain each generation. Never reuse the journal of a removed child, even
    // when Home advertises the same key for its replacement.
    internal static string ActiveJournal(string root, int parent, int location)
    {
        if(parent<1 || location<1) throw new ArgumentOutOfRangeException();
        string first=Path.Combine(root,parent.ToString(CultureInfo.InvariantCulture),new RoomTarget(location,[]).Key);
        var path=first;
        var visited=new HashSet<int>();
        while(Directory.Exists(Path.Combine(path,"cleanup")))
        {
            T Read<T>(string file) where T:class => System.Text.Json.JsonSerializer.Deserialize<T>(
                File.ReadAllText(Path.Combine(path,file+".json"))) ?? throw new InvalidDataException("Empty receipt");
            var old=Read<ManagedDeviceResult>("result");
            var expected=new ManagedDeviceRequest(parent,ParentModel,Version,new RoomTarget(location,[]).Key,
                "Touchpanel "+location.ToString(CultureInfo.InvariantCulture),ChildModel,location);
            if(!File.Exists(Path.Combine(path,"cleanup","result.json")) ||
                !CompatibleRequest(ManagedDeviceCommissioning.ReadRequest(Path.Combine(path,"request.json")),expected) ||
                old.DeviceId<=0 || old.State!="Ready" || !visited.Add(old.DeviceId) ||
                Read<ManagedDeviceCleanupResult>("cleanup/result") != new ManagedDeviceCleanupResult(old.DeviceId,true,true))
                throw new InvalidDataException("Incomplete room removal. Reconcile before continuing.");
            path=first+"-after-"+old.DeviceId.ToString(CultureInfo.InvariantCulture);
        }
        return path;
    }

    // The caller holds the lease and supplies an explicit, reviewed removal target.
    // This method never calls the parent's configuration wizard.
    internal static async Task<ManagedDeviceCleanupResult> RemoveAsync(ConfigurationClient home,int parent,
        int location,int expectedId,string journalRoot, CancellationToken ct=default)
    {
        var journal=ActiveJournal(journalRoot,parent,location);
        if(!Directory.Exists(journal) || expectedId<1) throw new InvalidOperationException("Missing active child receipt.");
        var current=await EnsureAsync(home,parent,location,journalRoot,ct);
        if(current.DeviceId!=expectedId) throw new InvalidOperationException("The child was replaced. Review the new identity.");
        var before=(await home.GetDevicesAsync(ct)).Where(x=>x.ParentDeviceId==parent).ToArray();
        var child=before.Single(x=>x.Id==expectedId);
        // A numeric self ID is sufficient to recognise an existing placement with
        // receipts. Removing it can leave a second copy in the parent's saved list.
        if(child.ManagedDeviceId!=new RoomTarget(location,[]).Key)
            throw new InvalidDataException("Managed key is missing or changed. Home may restore this child after restart. Reconcile the parent before removal.");
        if(!child.PropertyValues.TryGetValue("homeLocationId",out var own) ||
            own.ToString()!=location.ToString(CultureInfo.InvariantCulture)) throw new InvalidDataException("Room declaration mismatch");
        async Task<JsonElement> Programming(string command,object args)=>
            await home.ExecuteConfigurationCommandAsync("v2/Programming","cp.programming:"+command,args,ct)
            ?? throw new InvalidDataException("Programming could not be verified.");
        var map=(await DriverConfigurationInspection.GetAsync(home,parent,ct)).Items.Single(x=>x.Id=="RoomMap")
            .CurrentValue?.GetString() ?? throw new InvalidDataException("Missing room map.");
        var expectedEvents = RoomMap.Parse(map).Single(x => x.Location == location).Devices
            .Select(RoomMap.EventId).Order(StringComparer.Ordinal).ToArray();
        var devices=await Programming("getProgrammableEntitiesWithEvents",new{locationId=location});
        var entity=devices.EnumerateArray().SingleOrDefault(x=>x.GetProperty("Id").GetInt32()==expectedId);
        JsonElement[] events=[];
        if(entity.ValueKind!=JsonValueKind.Undefined)
        {
            var groups=await Programming("getProgrammableEvents",new{programmableEntities=new[]{entity}});
            events=groups.EnumerateArray().SelectMany(g=>g.GetProperty("Events").EnumerateArray()).ToArray();
        }
        // Home adds readyIndicator OnChanged and OffChanged events. Compare the
        // map to selection events only, but guard programming on every event.
        if(!events.Select(e=>e.GetProperty("EventSource").GetString() ?? throw new InvalidDataException("No event source"))
            .Where(id=>id.StartsWith("selectDevice",StringComparison.Ordinal)).Order(StringComparer.Ordinal).SequenceEqual(expectedEvents))
            throw new InvalidDataException("Room event list differs from the stored map.");
        foreach(var ev in events)
            if((await Programming("getMode",new{programmableEntity=entity,eventInfo=ev})).GetProperty("Type").GetString()!="None")
                throw new InvalidOperationException("This child has programming. Migrate the assignments before removal.");
        var outcome=await ManagedDeviceCommissioning.RemoveCreatedAsync(home,journal,TimeSpan.FromSeconds(25),ct);
        var after=(await home.GetDevicesAsync(ct)).Where(x=>x.ParentDeviceId==parent).ToArray();
        if(!outcome.Removed || !outcome.OtherDevicesPreserved || outcome.DeviceId!=expectedId ||
            after.Length!=before.Length-1 || before.Where(x=>x.Id!=expectedId).Any(x=>!after.Any(y=>
              y.Id==x.Id && y.LocationId==x.LocationId && y.ManagedDeviceId==x.ManagedDeviceId && y.Model==x.Model)))
            throw new InvalidDataException("Room removal needs reconciliation.");
        return outcome;
    }

    internal static async Task<ManagedDeviceResult> EnsureAsync(ConfigurationClient home, int parent,
        int location, string journalRoot, CancellationToken ct = default)
    {
        if (parent < 1 || location < 1) throw new ArgumentOutOfRangeException();
        var target = new RoomTarget(location, []);
        if ((await home.GetLocationsAsync(ct)).Count(r => r.Id == location && r.Category == "Room") != 1)
            throw new InvalidOperationException("Select an existing Home room.");
        var journal = ActiveJournal(journalRoot,parent,location);
        var request = new ManagedDeviceRequest(parent, ParentModel, Version, target.Key,
            "Touchpanel " + location.ToString(CultureInfo.InvariantCulture), ChildModel, location);
        var inventory = await home.GetDevicesAsync(ct);
        var existing = inventory.Where(d => d.ParentDeviceId == parent && d.LocationId == location).ToArray();
        // Home keeps advertising commissioned children. A renamed or moved child
        // still belongs to this key, even if the installer has lost its receipt.
        var sameKey = inventory.Where(d => d.ParentDeviceId == parent && d.ManagedDeviceId == target.Key).ToArray();
        if (Directory.Exists(journal))
        {
            if (!File.Exists(Path.Combine(journal,"result.json")) ||
                !CompatibleRequest(ManagedDeviceCommissioning.ReadRequest(Path.Combine(journal,"request.json")),request))
                throw new InvalidDataException("Interrupted or mismatched commission. Inspect the receipt before continuing.");
            var result = System.Text.Json.JsonSerializer.Deserialize<ManagedDeviceResult>(
                await File.ReadAllTextAsync(Path.Combine(journal, "result.json"), ct));
            if (result?.State != "Ready") throw new InvalidDataException("Child setup is incomplete.");
            var saved=ManagedDeviceCommissioning.ReadRequest(Path.Combine(journal,"request.json"));
            var current = saved==request ? await ManagedDeviceCommissioning.ObserveCreatedAsync(home, journal, ct) :
                ObserveUpgrade(journal,saved,result,inventory);
            bool matches = sameKey.Length == 1 && sameKey[0].Id == current.DeviceId;
            if (sameKey.Length == 0 && existing.Length == 1 && SelfIdMatches(existing[0], location))
            {
                matches = (await AdvertisedRooms(home, parent, ct)).Contains(target.Key);
            }
            if (current.DeviceId != result.DeviceId || existing.Length != 1 || existing[0].Id != current.DeviceId ||
                !matches || current.State != "Ready")
                throw new InvalidDataException("The recorded room child needs reconciliation.");
            return current;
        }
        if (existing.Length != 0 || sameKey.Length != 0 || inventory.Any(d => d.ParentDeviceId == parent &&
            (d.Name == request.Name || d.PropertyValues.TryGetValue("homeLocationId", out var ownRoom) &&
                ownRoom.ToString() == location.ToString(CultureInfo.InvariantCulture))))
            throw new InvalidOperationException("Existing child without a matching receipt. Reconcile before commissioning.");
        if (!(await AdvertisedRooms(home, parent, ct)).Contains(target.Key))
            throw new InvalidOperationException("The parent has not advertised the requested room.");
        var created = await ManagedDeviceCommissioning.CommissionAsync(home, request, journal, TimeSpan.FromSeconds(20), ct);
        if (created.State != "Ready") throw new InvalidOperationException("Commissioning needs attention. Retain the journal.");
        return created;
    }
}
