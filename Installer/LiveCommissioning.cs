// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace TouchpanelDirect.Setup;

internal sealed record Site(string Name,string Host,string Bindings,bool EnableCommissioning=false,string? WeatherKeyFile=null,bool NoWeather=false,
    int UtcMinutes=0,double? Latitude=null,double? Longitude=null);
internal sealed record Change(string Action,int Parent,string Revision,int Location,int Child=0,
    string? Name=null,int[]? Devices=null,string? Kind=null,string? Address=null,string? IpId=null,
    string? Profile=null,string? Source=null,ActionSelection? Actions=null,string? EventMode=null, string? RfId=null, string[]? RfIds=null, string? Project=null);
internal sealed class ReviewException(string message):Exception(message);

internal static partial class LiveCommissioning
{
    static readonly JsonSerializerOptions Compact=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    static void Require(bool condition,string message){
        if(!condition)throw new ReviewException(message);
    }
    static bool Text(string? s,int max)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=max&&!s.Any(char.IsControl);
    static string CleanPin(string pin)=>pin.Replace(":","").ToUpperInvariant();

    // The browser cannot supply a host, credentials, a raw configuration, or another panel's settings.
    internal static string Patch(string original,Change c,string label,string host,string pin,Site? site=null){
        Require(c.Action is "assign" or "update" or "unassign","Unknown panel operation.");
        Require(c.Location>0&&c.Child>0&&Regex.IsMatch(c.IpId??"",@"\A[0-9A-F]{2}\z") &&
            Convert.ToInt32(c.IpId,16) is >=3 and <=254,"Choose IP ID 03 to FE.");
        Require(IPAddress.TryParse(c.Address,out var ip)&&ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork
            &&ip.ToString()==c.Address&&ip.GetAddressBytes()[0] is >0 and <224 and not 127&&c.Address!=host,
            "Use a different, valid IPv4 address for each panel.");
        bool remote = c.Kind == "TSR-302";
        Require(remote || c.Kind is "Touchpanel" or "TSR-310" or "Go", "Select a supported panel or remote.");
        if (c.RfIds != null)
        {
            Require(remote && c.Action == "assign" && c.RfId == null && c.RfIds.Length is > 0 and <= 16 &&
                c.RfIds.Distinct().Count() == c.RfIds.Length, "Choose unique RF IDs on this gateway.");
            foreach (var rf in c.RfIds)
                original = Patch(original, c with { RfId = rf, RfIds = null }, label, host, pin, site);
            return original;
        }
        Require(remote ? Regex.IsMatch(c.RfId ?? "", @"\A[0-9A-F]{2}\z") &&
            Convert.ToInt32(c.RfId, 16) is >= 3 and <= 254 : c.RfId == null, "Choose an RF ID from 03 to FE.");
        bool first=string.IsNullOrWhiteSpace(original)||original=="[]";
        if(first&&site!=null){
            Require(site.Host==host&&site.UtcMinutes is >=-720 and <=840,"Check the site address and UTC offset.");
            Require((site.Latitude==null&&site.Longitude==null)||
                (site.Latitude is >=-90 and <=90&&site.Longitude is >=-180 and <=180),
                "Set both weather coordinates within range or leave both empty.");
        }
        var plan=first?
            new JsonObject{["Host"]=host,["Certificate"]=CleanPin(pin),["Rooms"]=new JsonArray(),["UtcMinutes"]=site?.UtcMinutes??0}:
            JsonNode.Parse(original)!.AsObject();
        if(first&&site?.Latitude!=null){
            plan["Latitude"]=site.Latitude.Value;
            plan["Longitude"]=site.Longitude!.Value;
        }
        Require((string?)plan["Host"]==host&&CleanPin((string)plan["Certificate"]!)==CleanPin(pin),
            "Check the platform processor address and certificate before editing.");
        var rooms=plan["Rooms"]!.AsArray();
        var room=rooms.SingleOrDefault(x=>(int)x!["Location"]! == c.Location);
        if(room==null){
            Require(c.Action=="assign"&&Text(c.Source,100)&&Text(label,100),"Choose a primary source for the room.");
            room=new JsonObject{["Location"]=c.Location,["Label"]=label,["Source"]=c.Source,["Panels"]="[]"};
            rooms.Add(room);
        }
        var list=JsonNode.Parse((string)room["Panels"]!)!.AsArray();
        var item = list.SingleOrDefault(x =>
            string.Equals((string?)x!["IpId"], c.IpId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals((string?)x!["RfId"], c.RfId, StringComparison.OrdinalIgnoreCase));
        if(c.Action=="assign"){
            Require(item == null, "This panel or gateway and RF ID pair is already assigned.");
            Require((string?)room["Source"]==c.Source,"Match the existing primary source.");
            item=new JsonObject{["Kind"]=c.Kind,["IpId"]=c.IpId,["Address"]=c.Address,["Room"]=c.Location};
            if (remote) item["RfId"] = c.RfId;
            if (c.Kind == "Go")
            {
                Require(Regex.IsMatch(c.Project ?? "", @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,62}\z"), "Choose a valid Go project name.");
                item["Project"] = c.Project;
            }
            list.Add(item);
        }else Require(item!=null&&(string?)item["Address"]==c.Address&&(string?)item["Kind"]==c.Kind,
            "This endpoint has changed. Refresh the room.");
        if(c.Action=="unassign"){
            Require(list.Count>1||rooms.Count>1,"Keep at least one active panel on the platform.");
            list.Remove(item);
            if(list.Count==0)rooms.Remove(room);
        }else{
            Require(c.Profile is {Length:>0 and <=16384},"Choose a valid panel profile.");
            var profile=JsonNode.Parse(c.Profile!)!.AsObject();
            Require((int?)profile["Version"]==1&&Text((string?)profile["Name"],64)&&
                profile["Bindings"] is JsonArray {Count:>0 and <=256},"Check the profile version, name and inputs.");
            Require((string?)item!["ProfileJson"]!=c.Profile,"This profile is already installed.");
            if (profile["Sources"] is JsonArray sources)
            {
                foreach (var source in sources)
                    Require(((int?)source?["Bank"] ?? 0) is >= 0 and <= 32, "Use an event bank from 0 to 32.");
            }
            item["ProfileJson"]=c.Profile;
        }
        if(list.Count>0){
            Require(Text((string?)list[0]!["ProfileJson"],16384),"The first panel must define the room profile.");
            var saved=list.ToJsonString(Compact);
            Require(saved.Length<=65536,"The room panel list exceeds the driver limit.");
            room["Panels"]=saved;
        }
        var result=plan.ToJsonString(Compact);
        // Reuse the reader to enforce cross-room endpoint and IP ID uniqueness.
        var ids=rooms.Select(r=>(int)r!["Location"]!).ToArray();
        try{PlatformReader.Snapshot(string.Join(';',ids.Select(i=>i+":")),result,"",[],ids.ToDictionary(i=>i,i=>(string?)""));}
        catch(InvalidDataException){throw new ReviewException("Use one address and IP ID per gateway or IP panel. An RF ID can appear only once on each gateway.");}
        try
        {
            var endpoints = new List<Runtime.PanelSpec>();
            foreach (var row in rooms)
            {
                var json = (string)row!["Panels"]!;
                var siteMap = new Runtime.Installation(host, (int)row["Location"]!, (string)row["Label"]!,
                    (string)row["Source"]!, 0, null, null, Runtime.PanelSpec.FirstProfile(json));
                endpoints.AddRange(Runtime.PanelSpec.LoadPlatform(siteMap, json));
            }
            Runtime.PanelSpec.ValidatePlatform(endpoints.ToArray());
        }
        catch (InvalidDataException error)
        {
            throw new ReviewException("Check the panel mapping. " + error.Message);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or
            System.Runtime.Serialization.SerializationException or InvalidOperationException)
        {
            throw new ReviewException("Check profile fields, joins, source slots and app assignments.");
        }
        return result;
    }

    sealed record State(string Map,string Setup,string Revision,DeviceInfo[] Children,DeviceInfo[] Inventory,
        Dictionary<int,string?> Names,RoomTarget[] Rooms, bool Diagnostics);
    static async Task<State> Read(ConfigurationClient h,int parent,CancellationToken ct){
        var info=await DriverConfigurationInspection.GetAsync(h,parent,ct);
        Require(info.Model==RoomCommissioning.ParentModel&&info.IsConfigured==true&&
            PlatformInstall.Build(info.Version),
            $"Select a configured Touchpanel Direct {RoomCommissioning.Version} platform.");
        string Value(string id)=>info.Items.Single(i=>i.Id==id).CurrentValue?.ToString()??"";
        var map=Value("RoomMap");var setup=Value("PanelSetup");
        var names=(await h.GetLocationsAsync(ct)).Where(r=>r.Category=="Room").ToDictionary(r=>r.Id,r=>r.Name);
        var all=(await h.GetDevicesAsync(ct)).ToArray();
        var children=all.Where(x=>x.ParentDeviceId==parent).ToArray();
        var snapshot=JsonSerializer.SerializeToElement(PlatformReader.Snapshot(map,setup,"",children,names));
        Require(snapshot.GetProperty("unmatched").GetArrayLength()==0,"Resolve unmatched children first.");
        var targets=RoomMap.Parse(map).Select(r=>new RoomTarget(r.Location,r.Devices,r.Mode,r.Retained)).ToArray();
        Require(targets.All(t=>names.ContainsKey(t.Location)&&t.Location!=1001),"Resolve missing or system rooms first.");
        bool diagnostics = bool.TryParse(info.Items.FirstOrDefault(i => i.Id == "EnableDiagnostics")?.CurrentValue?.ToString(), out var enabled) && enabled;
        return new(map,setup,snapshot.GetProperty("revision").GetString()!,children,all,names,targets,diagnostics);
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task<object> Apply(Site site,Change c){
        Require(site.EnableCommissioning&&c.Parent>0&&c.Action is "events" or "room" or "assign" or "update" or "unassign" or "previewActions" or "bindActions" or "checkBindings" or "rememberBindings" or "restoreBindings",
            "Live commissioning is disabled for this site or operation.");
        var auth=ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
        var pin=auth.CertificateSha256;
        Require(!string.IsNullOrWhiteSpace(pin)&&!string.IsNullOrWhiteSpace(auth.SshFingerprint),
            "Verify the saved certificate and SSH identity in DevTools.");
        var creds=new NetworkCredential(auth.UserName,auth.Password);
        var run=Guid.NewGuid().ToString("N");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "TouchpanelDirect","Commissioning",CleanPin(pin!));
        var dir=Path.Combine(root,run);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(c.Action is "previewActions" or "bindActions" or "checkBindings" or "rememberBindings" or "restoreBindings" or "events"?480:110));var ct=timeout.Token;
        using var lease=c.Action is "previewActions" or "checkBindings" or "rememberBindings"?null:await ProcessorOperationLease.AcquireAsync(site.Host,creds,auth.SshFingerprint!,run,ct);
        string phase="Preflight";
        try{
            await using var h=await ConfigurationClient.ConnectAsync(new ProcessorConnectionOptions{
                Host=site.Host,CertificateSha256=pin},creds,ct);
            var before=await Read(h,c.Parent,ct);
            Require(before.Revision==c.Revision,"The installation changed. Refresh and review it again.");
            if(c.Action is "previewActions" or "bindActions" or "checkBindings" or "rememberBindings" or "restoreBindings"){
                phase="Home programming";
                if (c.Action is "checkBindings" or "rememberBindings" or "restoreBindings")
                    return await CheckBindings(h, before, c, dir, run, ct);
                return await Bind(h,before,c,dir,run,ct);
            }
            int location=c.Location, child=c.Child;
            var setup=before.Setup;var map=before.Map;
            Dictionary<string, string>? programming = null;
            var target=before.Rooms.SingleOrDefault(r=>r.Location==location);
            if(c.Action=="room"){
                Require(location==0?Text(c.Name,50)&&!before.Names.Values.Any(n=>string.Equals(n,c.Name!.Trim(),StringComparison.OrdinalIgnoreCase)):
                    location>0&&location!=1001&&before.Names.ContainsKey(location),"Choose an available room or a new unique room name.");
                Require(!before.Children.Any(d=>d.LocationId==location),"This room already has a child.");
                Require((c.Devices??[]).All(id=>before.Inventory.Any(d=>d.Id==id&&d.Id!=c.Parent&&d.ParentDeviceId!=c.Parent)),
                    "A selected device is unavailable.");
            }else{
                Require(target!=null&&before.Children.Any(d=>d.Id==child&&d.LocationId==location&&d.ManagedDeviceId==target.Key),
                    "The target child does not match the room.");
                var nextMode = target!.Mode;
                if (c.Action == "events")
                {
                    Require(c.EventMode is RoomMap.BASIC or RoomMap.ADVANCED && c.EventMode != target.Mode,
                        "Choose a different visibility setting.");
                    nextMode = c.EventMode!;
                }
                else
                    setup = Patch(before.Setup,c,before.Names[location]!,site.Host,pin!,site);

                if (nextMode != RoomMap.LEGACY)
                {
                    phase = "Existing event assignments";
                    programming = await ProgrammingSnapshot(h, target, child, before.Setup, ct);
                    var retained = Retain(programming, ProfileEvents(setup, location, nextMode));
                    map = RoomCommissioning.Encode(before.Rooms.Select(r => r.Location == location
                        ? r with { Mode = nextMode, Retained = retained } : r));
                }
            }
            var token=before.Inventory.SelectMany(d=>d.PropertyValues.Values)
                .Where(v=>v.ValueKind==JsonValueKind.Object&&v.TryGetProperty("WebApiSettings",out _))
                .Select(v=>v.GetProperty("WebApiSettings").GetProperty("AuthenticationToken").GetString()).Distinct().SingleOrDefault();
            Require(!string.IsNullOrWhiteSpace(token),"The processor Web API credential is unavailable.");
            var wx=string.IsNullOrEmpty(site.WeatherKeyFile)?null:File.ReadAllText(site.WeatherKeyFile).Trim();
            Require(!string.IsNullOrWhiteSpace(wx)||string.IsNullOrWhiteSpace(before.Setup)||before.Setup=="[]"||site.NoWeather,
                "Select the saved weather key file before replacing masked settings.");
            Directory.CreateDirectory(dir);
            var restore=JsonSerializer.SerializeToUtf8Bytes(new{site.Host,c.Parent,before.Map,before.Setup,WebToken=token,
                WeatherKey=wx,Children=before.Children.Select(d=>new{d.Id,d.ManagedDeviceId,d.LocationId})});
            LocalRecords.Save(Path.Combine(dir, "before" + LocalRecords.Extension), restore);
            File.WriteAllText(Path.Combine(dir,"request.json"),JsonSerializer.Serialize(new{c.Action,c.Parent,c.Location,c.Child,c.IpId,c.RfId,c.RfIds,c.Revision}));
            async Task Send(string next,CancellationToken cancel){
                const string prefix="cp.driverConfiguration:";
                var first=await h.ExecuteDeviceCommandAsync(c.Parent,prefix+"getFirstConfigurationStep",new{isReconfiguring=false},cancel);
                Require(first?.GetProperty("Id").GetString()=="Settings"&&first.Value.GetRawText().Contains("PanelSetup"),
                    "The platform settings step is unavailable.");
                var fresh=await Read(h,c.Parent,cancel);
                Require(fresh.Revision==before.Revision && fresh.Diagnostics == before.Diagnostics,"The installation changed before apply. Refresh and review.");
                if (programming != null)
                {
                    var latest = await ProgrammingSnapshot(h, target!, child, before.Setup, cancel);
                    Require(latest.Count == programming.Count && programming.All(p => latest.GetValueOrDefault(p.Key) == p.Value),
                        "Programming changed during review. Refresh and try again.");
                }
                var settings=new Dictionary<string,string>{{"RoomMap",next}};
                if (fresh.Diagnostics)
                    settings["EnableDiagnostics"] = "true";
                if(!string.IsNullOrWhiteSpace(setup)){
                    settings["PanelSetup"]=setup;settings["WebToken"]=token!;
                    if(!string.IsNullOrEmpty(wx))settings["WeatherKey"]=wx;
                }
                phase="Platform settings";
                var result=await h.ExecuteDeviceCommandAsync(c.Parent,prefix+"applyConfigurationStep",new{
                    stepId="Settings",configurationItemValues=settings,isReconfiguring=false},cancel);
                if(result is {ValueKind:JsonValueKind.Array} a && a.GetArrayLength()!=0)
                    throw new InvalidDataException("Settings rejected");
            }
            if(c.Action=="room"){
                if(location==0){
                    phase="Room creation";
                    var created=await h.CreateRoomAsync(c.Name!.Trim(),TimeSpan.FromSeconds(20),ct);
                    Require(created.Created,"Room already exists. Reopen it.");
                    location=created.Room.Id;
                    File.WriteAllText(Path.Combine(dir,"room.json"),JsonSerializer.Serialize(new{location}));
                }
                var desired=target==null?before.Rooms.Append(new RoomTarget(location,c.Devices??[],RoomMap.BASIC)).ToArray():before.Rooms;
                map=RoomCommissioning.Encode(desired);
                phase="Catalogue verification";
                await RoomCommissioning.ExpandAsync(h,c.Parent,before.Rooms,desired,ct,Send);
                var expanded=await Read(h,c.Parent,ct);
                if(expanded.Map!=map||expanded.Setup!=setup)throw new InvalidDataException();
                phase="Child placement";
                child=(await RoomCommissioning.EnsureAsync(h,c.Parent,location,Path.Combine(root,"children"),ct)).DeviceId;
            }else await Send(map,ct);
            phase="Readback";
            for(int attempt=0;attempt<12;attempt++){
                await Task.Delay(500,ct);
                var after=await Read(h,c.Parent,ct);
                if(after.Map!=map||after.Setup!=setup)continue;
                Require(after.Children.Length==before.Children.Length+(c.Action=="room"?1:0)&&
                    before.Children.All(d=>after.Children.Any(x=>x.Id==d.Id&&x.LocationId==d.LocationId&&x.ManagedDeviceId==d.ManagedDeviceId))
                    &&after.Children.Any(d=>d.Id==child&&d.LocationId==location),
                    "Child ownership changed. Inspect the installation before continuing.");
                var installed = after.Rooms.Single(r => r.Location == location);
                if (installed.Mode != RoomMap.LEGACY)
                {
                    phase = "Home programming visibility";
                    var expected = VisibleEvents(setup, installed);
                    try
                    {
                        var observed = await ProgrammingEvents(h, location, child, ct);
                        if (!expected.SetEquals(observed.Events.Keys))
                            continue;
                        if (programming != null && !programming.Where(p => p.Value != "Unprogrammed")
                            .All(p => observed.Events.TryGetValue(p.Key, out var ev) && ProgrammingState(ev) == p.Value))
                            continue;
                    }
                    catch (ProcessorApiException) when (attempt < 11)
                    {
                        // Readback can briefly fail while Home refreshes the definition. Never replay the write.
                        continue;
                    }
                }
                var receipt=new{run,location,child,action=c.Action,verified=true};
                File.WriteAllText(Path.Combine(dir,"verified.json"),JsonSerializer.Serialize(receipt));
                return receipt;
            }
            throw new InvalidDataException();
        }catch(ReviewException){throw;}
        catch(Exception e){throw new ReviewException($"{phase} could not be verified ({e.GetType().Name}). Refresh before retrying. Record {run}.");}
        finally{using var release=new CancellationTokenSource(TimeSpan.FromSeconds(20));if(lease!=null)await lease.ReleaseAsync(release.Token);}
    }
}
