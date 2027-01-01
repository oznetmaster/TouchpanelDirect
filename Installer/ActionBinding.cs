// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.Versioning;
using CrestronHomeDevTools;

namespace TouchpanelDirect.Setup;

internal sealed record ActionSelection(Dictionary<int,int> Targets,string? Review=null,string[]? Add=null,Dictionary<string,int>? Replace=null);
internal static partial class LiveCommissioning
{
    internal sealed record Route(string Event,int Slot,string Key);
    internal sealed record Assignment(string Event,int Slot,int Target,string Operation,int? Digit,string Status,string? AppId=null);
    sealed record Alias(string Action,string Target);
    sealed record Source(int Slot,int Bank,Alias[]? Controls);
    sealed record Button(string? Press,string? Release);
    sealed record Player(int Slot, string[]? IconIds);
    sealed record Grid(int Slot, int FirstEvent, string[] Icons, string? Player = null);
    sealed record Profile(Source[]? Sources, Button[] Bindings, Grid[]? Grids = null,
        Player? Playback = null, Player[]? Players = null);

    static bool ValidApp(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{1,80}\z");

    static IEnumerable<Route> Applications(Profile profile)
    {
        foreach (var grid in profile.Grids ?? [])
        {
            if (grid.Player != null)
                continue;

            var player = profile.Playback?.Slot == grid.Slot ? profile.Playback :
                profile.Players?.FirstOrDefault(p => p.Slot == grid.Slot);
            var ids = player?.IconIds;
            Require(grid.Icons is { Length: >= 1 and <= 72 } && grid.FirstEvent >= 1 &&
                grid.FirstEvent <= 73 - grid.Icons.Length && (ids == null || ids.Length == grid.Icons.Length),
                "Check the app grid, event range and launch IDs.");
            for (int index = 0; index < grid.Icons!.Length; index++)
            {
                var id = ids?[index];
                yield return new Route("control" + RoomMap.AppEvent(grid.FirstEvent + index), grid.Slot,
                    id != null && ValidApp(id) ? "App." + id : "MissingAppId");
            }
        }
    }

    static IEnumerable<string> Profiles(string setup, int location)
    {
        if (string.IsNullOrWhiteSpace(setup) || setup == "[]")
            return [];
        using var plan = JsonDocument.Parse(setup);
        var room = Items(plan.RootElement, "Rooms").SingleOrDefault(r => r.GetProperty("Location").GetInt32() == location);
        if (room.ValueKind != JsonValueKind.Object)
            return [];
        using var panels = JsonDocument.Parse(S(room, "Panels"));
        return panels.RootElement.EnumerateArray().Where(x => x.TryGetProperty("ProfileJson", out var p) &&
            !string.IsNullOrWhiteSpace(p.ToString())).Select(x => S(x, "ProfileJson")).Distinct().ToArray();
    }

    internal static HashSet<string> ProfileEvents(string setup, int location, string mode)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in Profiles(setup, location))
        {
            var profile = JsonSerializer.Deserialize<Profile>(json)!;
            if (mode != RoomMap.BASIC)
                result.UnionWith(Applications(profile).Select(app => app.Event));
            foreach (var src in profile.Sources ?? [new Source(1, 1, null)])
            foreach (var input in profile.Bindings.SelectMany(b => new[] { b.Press, b.Release }).OfType<string>().Distinct())
            {
                if (input == "TogglePower")
                    continue;
                var action = src.Controls?.FirstOrDefault(a => a.Action == input)?.Target ?? input;
                var name = RoomMap.ControlName(mode, src.Bank, action);
                if (name.Length != 0)
                    result.Add("control" + name);
            }
        }
        return result;
    }

    static async Task<(JsonElement Entity, Dictionary<string, JsonElement> Events)> ProgrammingEvents(
        ConfigurationClient home, int location, int child, CancellationToken token)
    {
        async Task<JsonElement> Read(string command, object data) =>
            await home.ExecuteConfigurationCommandAsync("v2/Programming", "cp.programming:" + command, data, token)
                ?? throw new ReviewException("Cannot read Home programming.");
        var entity = (await Read("getProgrammableEntitiesWithEvents", new { locationId = location }))
            .EnumerateArray().Single(e => Id(e) == child);
        var events = (await Read("getProgrammableEvents", new { programmableEntities = new[] { entity } }))
            .EnumerateArray().SelectMany(g => Items(g, "Events"))
            .Where(e => S(e, "EventSource").StartsWith("control", StringComparison.Ordinal))
            .ToDictionary(e => S(e, "EventSource"), StringComparer.Ordinal);
        return (entity, events);
    }

    internal static HashSet<string> VisibleEvents(string setup, RoomTarget room)
    {
        var list = ProfileEvents(setup, room.Location, room.Mode);
        if (room.Retained.Length > 0)
            list.UnionWith(room.Retained.Split(',').Select(n => "control" + n));
        return list;
    }

    internal static string ProgrammingState(JsonElement ev) =>
        ev.TryGetProperty("ProgrammingCompletenessState", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : throw new ReviewException("Home did not report event programming. Refresh before trying again.");

    // On Home 4.013 hiding a programmed event can remove its sequence. Never hide a
    // complete, incomplete or unfamiliar assignment. Only explicitly empty events qualify.
    internal static string Retain(Dictionary<string, string> current, HashSet<string> visible) =>
        string.Join(",", current.Where(p => !visible.Contains(p.Key) && p.Value != "Unprogrammed")
            .Select(p => p.Key["control".Length..]).Order(StringComparer.Ordinal));

    static async Task<Dictionary<string, string>> ProgrammingSnapshot(ConfigurationClient home,
        RoomTarget room, int child, string setup, CancellationToken token)
    {
        var (_, events) = await ProgrammingEvents(home, room.Location, child, token);
        Require(room.Mode == RoomMap.LEGACY ? events.Count == 1196 +
            VisibleEvents(setup, room).Count(k => k.StartsWith("controlApp", StringComparison.Ordinal)) :
            VisibleEvents(setup, room).SetEquals(events.Keys), "Home event visibility differs from the room. Refresh before continuing.");
        return events.ToDictionary(p => p.Key, p => ProgrammingState(p.Value), StringComparer.Ordinal);
    }
    // Use stable source event names even when a programmable event is hidden.
    internal static Route[] Routes(IEnumerable<string> profiles,HashSet<string> available){
        var routes=new HashSet<Route>();
        foreach(var json in profiles){
            var profile=JsonSerializer.Deserialize<Profile>(json)!;
            routes.UnionWith(Applications(profile));
            var actions=profile.Bindings.SelectMany(b=>new[]{b.Press,b.Release}).OfType<string>().Distinct();
            foreach(var src in profile.Sources??[new Source(1,1,null)])
            foreach(var original in actions){
                var key=src.Controls?.FirstOrDefault(x=>x.Action==original)?.Target??original;
                if(key is "Ignore" or "Main" or "Last" or "TogglePower" or "PowerOff" or "SelectSource"
                    ||key.StartsWith("Local.")||key.StartsWith("Route.")||key.EndsWith("Released"))continue;
                bool audio=key is "VolumeUpPressed" or "VolumeDownPressed" or "Mute";
                var custom=key.StartsWith("Custom");
                if(!audio&&!custom&&src.Bank==0)continue;
                if(src.Bank==1&&key=="Exit")key="Back";
                var ev="control"+key;
                if(!custom&&!audio&&(src.Bank!=1||!available.Contains(ev)))ev="controlSource"+src.Bank+key;
                if(custom)key=original;
                routes.Add(new(ev,audio?0:src.Slot,key));
            }
        }
        return routes.OrderBy(x=>x.Event,StringComparer.Ordinal).ThenBy(x=>x.Slot).ThenBy(x=>x.Key,StringComparer.Ordinal).ToArray();
    }

    internal static string[] Options(string key)=>key switch {
        "VolumeUpPressed"=>["audioLevel:raise"],"VolumeDownPressed"=>["audioLevel:lower"],"Mute"=>["audioLevel:toggleMute"],
        "Local.AppSwitcher"=>["appleTvAppSwitcher"],"Local.ControlCenter"=>["appleTvControlCenter"],
        "SkipBack" or "SkipForward"=>["appleTv"+key+"10"],
        "Guide"=>["fetchGuide","menuButton:guide","menuButton:home"],
        "Up" or "Down" or "Left" or "Right" or "Select" or "Back" or "Menu" or "Exit" or "Info"=>["menuButton:"+key.ToLowerInvariant()],
        "Play" or "Pause"=>["fetch"+key,"appleTv"+key,"roku"+key,"mediaPlayback:"+key.ToLowerInvariant()],
        "Search"=>["fetchSearch","menuButton:search"],
        "Rewind"=>["fetchRewind","rokuRewind","mediaPlayback:reverseScan"],
        "FastForward"=>["fetchFastForward","rokuFastForward","mediaPlayback:forwardScan"],
        "Text" or "Record" or "ChannelUp" or "ChannelDown" or "Stop"
            or "Red" or "Green" or "Yellow" or "Blue"=>["fetch"+key],
        "Enter"=>["numericKeypad:enter"],
        _ when key.StartsWith("App.", StringComparison.Ordinal) && ValidApp(key[4..]) => ["launchApplication"],
        _ when key.Length==6&&key.StartsWith("Digit")&&char.IsAsciiDigit(key[5])=>["numericKeypad:number"],
        _=>[]
    };

    static int Id(JsonElement o)=>o.GetProperty("Id").GetInt32();
    static string S(JsonElement o,string field)=>o.GetProperty(field).ToString();
    static JsonElement[] Items(JsonElement o,string key)=>o.GetProperty(key).EnumerateArray().ToArray();
    internal static Dictionary<string,object>? Arguments(JsonElement op,int? digit,string? appId=null){
        var args=new Dictionary<string,object>();
        foreach(var prompt in Items(op,"Prompts")){
            string k=S(prompt,"Key");
            if(k=="action")args.Add(k,"Pulse");
            else if(k=="ControllerFunction" && NativeVolume(S(op,"Id")) && Items(op,"Prompts").Length==1)
                args.Add(k,"Pulse");
            else if(k=="id" && appId != null && ValidApp(appId))args.Add(k,appId);
            else if(k=="value"&&digit.HasValue)args.Add(k,digit.Value);
            else return null;
        }
        return digit.HasValue&&!args.ContainsKey("value") || appId != null&&!args.ContainsKey("id") ? null : args;
    }
    internal static bool SameStep(JsonElement block,Assignment a,Dictionary<string,object> args){
        if(!block.TryGetProperty("Steps",out var steps)||steps.GetArrayLength()!=1)return false;
        var s=steps[0];
        if(S(s,"Type")!="Command"||!s.TryGetProperty("Target",out var target)||target.ValueKind!=JsonValueKind.Object||
            !target.TryGetProperty("Id",out var id)||id.ToString()!=a.Target.ToString()||
            !s.TryGetProperty("Operation",out var op)||op.ValueKind!=JsonValueKind.Object||
            !op.TryGetProperty("Id",out var cmd)||cmd.ToString()!=a.Operation)return false;
        var actual=Items(s,"Arguments");
        return actual.Length==args.Count&&args.All(p=>actual.Count(x=>S(x,"Key")==p.Key&&S(x,"Value")==p.Value.ToString())==1);
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    static async Task<object> Bind(ConfigurationClient h,State state,Change c,string dir,string run,CancellationToken ct){
        var selection=c.Actions??throw new ReviewException("Choose equipment first.");
        var targets=selection.Targets;
        Require(state.Children.Any(d=>d.LocationId==c.Location&&d.Id==c.Child&&d.ManagedDeviceId=="room"+c.Location),
            "Review the room child identity.");
        using var cfg=JsonDocument.Parse(state.Setup);
        var room=Items(cfg.RootElement,"Rooms").Single(x=>x.GetProperty("Location").GetInt32()==c.Location);
        using var panels=JsonDocument.Parse(S(room,"Panels"));
        var profiles=panels.RootElement.EnumerateArray().Where(x=>x.TryGetProperty("ProfileJson",out var p)&&
            !string.IsNullOrWhiteSpace(p.ToString())).Select(x=>S(x,"ProfileJson")).ToArray();
        Require(profiles.Length>0,"Assign a profile first.");
        async Task<JsonElement> Q(string cmd,object data)=>await h.ExecuteConfigurationCommandAsync(
            "v2/Programming","cp.programming:"+cmd,data,ct)??throw new InvalidDataException(cmd);
        async Task Write(string cmd,object data)=>await h.ExecuteConfigurationCommandAsync("v2/Programming","cp.programming:"+cmd,data,ct);
        var byLocation=new Dictionary<int,Dictionary<int,JsonElement>>();
        async Task<JsonElement> Entity(int id){
            var d=state.Inventory.Single(x=>x.Id==id);
            int location=d.LocationId??throw new ReviewException("Select a device with an assigned Home room.");
            if(!byLocation.TryGetValue(location,out var list))
                byLocation[location]=list=(await Q("getProgrammableEntitiesWithEvents",new{locationId=location})).EnumerateArray().ToDictionary(Id);
            if(!list.TryGetValue(id,out var e))throw new ReviewException("Home does not offer programming for device "+id+".");
            return e;
        }
        var entity=await Entity(c.Child);
        var events=(await Q("getProgrammableEvents",new{programmableEntities=new[]{entity}})).EnumerateArray()
            .SelectMany(g=>Items(g,"Events")).ToDictionary(x=>S(x,"EventSource"));
        var routes=Routes(profiles,events.Keys.ToHashSet()).Where(r => events.ContainsKey(r.Event)).ToArray();
        Require(targets.Count>0&&targets.All(x=>routes.Any(r=>r.Slot==x.Key)&&
            state.Inventory.Any(d=>d.Id==x.Value&&d.Id>0&&d.Id!=c.Parent&&d.ParentDeviceId!=c.Parent)),
            "Select current equipment for the mapped controls.");
        var ops=new Dictionary<int,Dictionary<string,JsonElement>>();
        foreach(int target in targets.Values.Distinct()){
            var actions=await Q("getSequenceOperations",new{programmableEntity=await Entity(target),operationType="Actions"});
            ops[target]=actions.EnumerateArray().Where(op=>op.GetProperty("Supported").GetBoolean()).ToDictionary(op=>S(op,"Id"));
        }
        object Context(JsonElement ev)=>new{programmableEntity=entity,eventInfo=ev};
        async Task<JsonElement> Block(JsonElement ev){
            var trigger=(await Q("getModeTriggers",Context(ev))).EnumerateArray().Single();
            return await Q("getSequenceProgrammingBlock",new{programmableEntity=entity,eventInfo=ev,trigger});
        }
        var saved = References(Path.GetDirectoryName(dir)!, c);
        var rows=new List<Assignment>();
        var prior=new Dictionary<string,JsonElement>();
        foreach(var group in routes.GroupBy(x=>x.Event)){
            if(!group.Any(x=>targets.ContainsKey(x.Slot)))continue;
            var route=group.First();
            int dest=targets.GetValueOrDefault(route.Slot);
            var row=new Assignment(route.Event,route.Slot,dest,"",null,"Unsupported");
            if(group.Any(r=>targets.GetValueOrDefault(r.Slot)!=dest||r.Key!=route.Key)){
                rows.Add(row with{Status="Shared event conflict"});continue;
            }
            var op=Options(route.Key).FirstOrDefault(ops[dest].ContainsKey);
            if(op==null||!events.TryGetValue(row.Event,out var ev)){rows.Add(row);continue;}
            row=row with{Operation=op, AppId=op=="launchApplication"?route.Key[4..]:null,Digit=op=="numericKeypad:number"?route.Key[5]-'0':null};
            var args=Arguments(ops[dest][op],row.Digit,row.AppId);
            if(args==null){rows.Add(row);continue;}
            var mode=await Q("getMode",Context(ev));
            prior.Add(row.Event,mode);
            var status=S(mode,"Type") switch{
                "None" when saved.ContainsKey(row.Event) => "Missing",
                "None"=>"Available",
                "Sequence" when SameStep(await Block(ev),row,args)=>"Matched",
                _=>"Protected"
            };
            rows.Add(row with{Status=status});
        }
        var parameters=rows.Where(r=>r.Status=="Available").Select(r=>Arguments(ops[r.Target][r.Operation],r.Digit,r.AppId));
        var review=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{c.Parent,c.Location,c.Child,c.Revision,rows,parameters})));
        if(c.Action=="previewActions")return new{review,rows};
        Require(selection.Review==review,"Programming changed. Preview again before applying.");
        var chosen=selection.Add??[];
        var adding=rows.Where(x=>x.Status=="Available"&&chosen.Contains(x.Event)).ToArray();
        Require(adding.Length>0&&adding.Length==chosen.Length,"Only reviewed, empty events can be selected.");
        Require((await Read(h,c.Parent,ct)).Revision==state.Revision,"The installation changed. Preview again.");
        Directory.CreateDirectory(dir);
        void Record(string file,object value){
            LocalRecords.Save(Path.Combine(dir, file + LocalRecords.Extension), JsonSerializer.SerializeToUtf8Bytes(value));
        }
        Record("actions-before",new{c.Parent,c.Child,c.Location,c.Revision,adding,prior});
        int count=0;
        foreach(var row in adding){
            var ev=events[row.Event];var context=Context(ev);
            var seq=(await Q("getAvailableModes",context)).EnumerateArray().Single(x=>S(x,"Type")=="Sequence");
            Require(S(await Q("getMode",context),"Type")=="None","Event changed. Stop and preview again. Record "+run);
            await Write("setMode",new{programmableEntity=entity,eventInfo=ev,mode=seq});
            var block=await Block(ev);
            Require(Items(block,"Steps").Length==0,"Sequence occupied. Stop and inspect record "+run);
            var args=Arguments(ops[row.Target][row.Operation],row.Digit,row.AppId)!;
            await Write("createSequenceCommandStep",new{programmingBlockId=Id(block),position=0,
                programmableEntity=await Entity(row.Target),operationId=row.Operation,
                operationArguments=args.Select(p=>new{key=p.Key,value=p.Value}).ToArray()});
            var readback=await Block(ev);
            Require(Id(readback)==Id(block)&&SameStep(readback,row,args),"Check sequence readback. Record "+run);
            Record("verified-"+(++count),new{row,readback});
        }
        return new{verified=true,run,child=c.Child,location=c.Location,added=count};
    }
}
