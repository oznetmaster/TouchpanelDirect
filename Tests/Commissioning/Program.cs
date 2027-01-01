// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Crestron.DeviceDrivers.EntityModel;
using CrestronHomeDevTools;
using TouchpanelDirect;
using TouchpanelDirect.Setup;
using static TouchpanelDirect.Setup.RoomCommissioning;

static void Check(bool ok,string details) { if (!ok) throw new Exception(details); }
static async Task Reject<T>(Func<Task> action) where T:Exception
{
    try { await action(); }
    catch(T) { return; }
    throw new Exception("Expected "+typeof(T).Name);
}

static async Task BindingRepairTests()
{
    static JsonElement Step(int id, int target, int digit) => JsonSerializer.SerializeToElement(new
    {
        Id = id, Type = "Command", Target = new { Id = target },
        Operation = new { Id = "numericKeypad:number" },
        Arguments = new object[] { new { Key = "action", Value = "Pulse" }, new { Key = "value", Value = digit } }
    });
    static LiveCommissioning.SequenceState Block(params JsonElement[] steps) => new("Sequence",
        JsonSerializer.SerializeToElement(new { Trigger = "press" }),
        JsonSerializer.SerializeToElement(new { Id = 5, Steps = steps }));

    foreach (string operation in new[] { "native:VolumeUp", "native:VolumeDown", "native:Power" })
    {
        var op = JsonSerializer.SerializeToElement(new { Id = operation, Prompts = new[] { new { Key = "ControllerFunction" } } });
        JsonElement Command(string value) => JsonSerializer.SerializeToElement(new
        {
            Type = "Command", Target = new { Id = 55 }, Operation = op,
            Arguments = new[] { new { Key = "ControllerFunction", Value = value } }
        });
        var captured = LiveCommissioning.CommandOf(Command("Pulse"));
        var resolved = LiveCommissioning.Arguments(op, null);
        bool allowed = operation != "native:Power";
        Check((captured != null) == allowed && (resolved != null) == allowed, "Native volume allowlist");
        if (allowed)
        {
            Check(captured!.Operation == operation && captured.Target == 55 &&
                captured.Arguments["ControllerFunction"] == "Pulse" && resolved!["ControllerFunction"].Equals("Pulse"),
                "Native volume pulse round trip");
        }
        Check(LiveCommissioning.CommandOf(Command("Press")) == null, "Do not convert hold to pulse");
    }
    var location = JsonSerializer.SerializeToElement(new { Id = 71, EntityType = "Location", LocationId = 62 });
    var device = JsonSerializer.SerializeToElement(new { Id = 71, EntityType = "Device", LocationId = 62 });
    Check(LiveCommissioning.RoomEntity(location, 71, 62) && !LiveCommissioning.RoomEntity(device, 71, 62)
        && !LiveCommissioning.RoomEntity(location, 71, 63) && !LiveCommissioning.RoomEntity(location, 70, 62),
        "Native audio target identity and room isolation");
    Check(LiveCommissioning.RoomAudio(new(71, "native:ToggleMute", new()))
        && !LiveCommissioning.RoomAudio(new(71, "native:Power", new()))
        && !LiveCommissioning.RoomAudio(new(71, "native:VolumeDown", new() { ["action"] = "Pulse" })),
        "Native audio command scope");
    Console.WriteLine("PASS native volume pulse capture and restore, unsupported native command and held input rejected");
    var original = Step(10, 55, 1);
    var redirect = Step(11, 56, 1);
    var extra = Step(12, 60, 4);
    var desired = LiveCommissioning.CommandOf(original)!;
    var sequence = new LiveCommissioning.SavedEvent(20, "controlSource2Digit1", [desired]);
    Check(LiveCommissioning.MatchedSteps(sequence, "None", null) == 0, "Empty migration event");
    Check(LiveCommissioning.MatchedSteps(sequence, "Sequence", Block(Step(88, 55, 1)).Block) == 1, "Repeat migration");
    foreach (var changed in new[] { Block(), Block(redirect), Block(original, extra), Block(Step(10, 55, 2)) })
        await Reject<ReviewException>(() => Task.FromResult(LiveCommissioning.MatchedSteps(sequence, "Sequence", changed.Block)));
    await Reject<ReviewException>(() => Task.FromResult(LiveCommissioning.MatchedSteps(sequence, "Toggle", null)));
    LiveCommissioning.HealthRow Inspect(LiveCommissioning.SequenceState x) =>
        LiveCommissioning.InspectBinding("controlSource2Digit1", desired, x);
    Check(Inspect(Block(Step(50, 55, 1))).Status == "Matched", "Renumbered step");
    Check(Inspect(Block(original, extra)).Status == "Extras", "Supplementary action");
    Check(Inspect(Block(extra, original)).Status == "Moved", "Preceding action");
    Check(Inspect(Block(original, original)).Status == "Duplicate", "Duplicate");
    Check(Inspect(Block(redirect)).Status == "Changed" &&
        Inspect(Block(Step(10, 55, 2))).Status == "Changed", "Target or argument change");
    Check(Inspect(Block(JsonSerializer.SerializeToElement(new { Type = "If" }))).Status == "Complex" &&
        Inspect(new("Scene")).Status == "Complex", "Do not edit custom logic");
    Check(Inspect(new("Hidden")).Status == "Hidden", "Missing event");
    Check(LiveCommissioning.InspectBinding("A", null, Block(original)).Status == "Untracked",
        "Do not auto-adopt modified programming");
    int writes = 0;
    async Task Exercise(LiveCommissioning.SequenceState state, int replace, string fault = "")
    {
        var baseline = state;
        var row = Inspect(state);
        var steps = state.Block?.GetProperty("Steps").EnumerateArray().ToList() ?? [];
        Task<LiveCommissioning.SequenceState> Read() => Task.FromResult(fault == "stale" ? Block(extra) : state);
        Task Enable()
        {
            writes++;
            state = Block();
            return Task.CompletedTask;
        }
        Task Insert(int id)
        {
            Check(id == 5, "Wrong block");
            writes++;
            steps.Insert(0, fault == "wrong" ? extra : original);
            state = Block(steps.ToArray());
            return Task.CompletedTask;
        }
        Task Remove(int id, int step)
        {
            Check(id == 5 && step == 11, "Unexpected removal");
            writes++;
            steps.RemoveAll(s => s.GetProperty("Id").GetInt32() == step);
            state = Block(steps.ToArray());
            return Task.CompletedTask;
        }
        var after = await LiveCommissioning.Repair(row, replace, baseline, Read, Enable, Insert, Remove, "trial");
        Check(LiveCommissioning.Restored(row, replace, baseline, after), "Restore mismatch");
    }
    await Exercise(new("None"), 0);
    await Exercise(Block(), 0);
    await Exercise(Block(redirect), 1);
    await Exercise(Block(extra, redirect), 2);
    await Exercise(Block(extra), 0);
    writes = 0;
    await Reject<ReviewException>(() => Exercise(Block(redirect), 1, "stale"));
    await Reject<ReviewException>(() => Exercise(Block(redirect), 2));
    await Reject<ReviewException>(() => Exercise(Block(original, extra), 1));
    await Reject<ReviewException>(() => Exercise(new("Scene"), 0));
    Check(writes == 0, "Unreviewed change");
    await Reject<ReviewException>(() => Exercise(Block(redirect), 1, "wrong"));
    Check(writes == 1, "Removed step after failed insertion");
    Console.WriteLine("PASS binding audit, reviewed repair, added actions, race and failed readback protection");
}
await BindingRepairTests();

static Platform Boot(string map)
{
    var args = new DriverControllerCreationArgs("offline", AppContext.BaseDirectory, new HostLog(), null);
    var p=new Platform(args);
    Check(p.Configuration.GetFirstConfigurationStep()?.Id=="Settings","Missing parent settings");
    p.Configuration.ApplyConfiguration(new Dictionary<string,string>{{"RoomMap",map}});
    Check(p.Configuration.GetStatus().ToString()=="Running" && p.Online,"Parent did not start");
    return p;
}
static List<string> Probe(Platform driver, RoomTarget[] rooms)
{
    var seen=new List<string>();
    foreach(var c in driver.SubControllers)
    {
        Check(c.Configuration.GetStatus().ToString()=="Running", "Child not running");
        var r=(Room)c.Entity;
        r.EventRaised+=(_,e)=>seen.Add(e.ControllerId+"/"+e.Event.EventId);
    }
    foreach(var t in rooms)
    {
        var c=driver.SubControllers.Single(c=>c.ControllerId==t.Key);
        var r=(Room)c.Entity;
        var def=r.GetState().Definition;
        Check(def.Events.Keys.Count(k=>k.StartsWith("selectDevice"))==t.Devices.Count && def.EventMetadata["controlUp"].Programmable && !r.SelectDevice(-1),"Device bounds");
        foreach(int device in t.Devices)
        {
            string key="selectDevice"+device;
            int n=seen.Count;
            Check(def.EventMetadata[key].Programmable && r.SelectDevice(device), "Missing programmable event");
            Check(seen.Count==n+1 && seen.Last()==t.Key+"/"+key,"Cross-room or missing event");
        }
    }
    return seen;
}

var assembly=typeof(Platform).Assembly;
var file=Path.Combine(AppContext.BaseDirectory,"TouchpanelDirect.pkg");
using var pkg=ZipFile.OpenRead(file);
using var dll=pkg.GetEntry("TouchpanelDirect.dll")!.Open();
Check(SHA256.HashData(dll).SequenceEqual(SHA256.HashData(File.ReadAllBytes(assembly.Location))),"Wrong package DLL");
Check(pkg.GetEntry("TouchpanelDirect.dat")!=null && pkg.GetEntry("LICENSE")!=null &&
    pkg.GetEntry("THIRD-PARTY-NOTICES.txt")!=null &&
    assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright.Contains("2026 Neil Colvin"),"Missing package content");
using var meta=JsonDocument.Parse(assembly.GetManifestResourceStream("TouchpanelDirect.json")!);
var info=meta.RootElement.GetProperty("GeneralInformation");
var model=info.GetProperty("BaseModel").GetString()!;
var version=info.GetProperty("DriverVersion").GetString()!;
Check(model==ParentModel && version==RoomCommissioning.Version && info.GetProperty("DeviceType").GetString()=="Platform", "Installer identity");
Console.WriteLine($"Package {model} {version} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}");
Console.WriteLine(typeof(ConfigurationClient).Assembly.FullName);
var journal=Path.Combine(AppContext.BaseDirectory,"receipts",Guid.NewGuid().ToString("N"));
using(var packaged=File.OpenRead(file))PlatformInstall.Inspect(file,packaged);
await Reject<ReviewException>(()=>Task.Run(()=>PlatformInstall.Inspect(file,new MemoryStream([0,1]))));
static DeviceInfo CatalogueFixture(object[] items, bool extended = false)
{
    string property = extended ? "cp.platformController:managedDevicesExtended" : "platform:managedDevices";
    return new DeviceInfo { Model = ParentModel, PropertyValues = new() { [property] = JsonSerializer.SerializeToElement(items) } };
}
var releaseEntry = new { Id = "room20", Name = "Touchpanel 20", SerialNumber = "room20" };
Check(RoomKeys(CatalogueFixture([releaseEntry])).SetEquals(["room20"]), "Release descriptor");
Check(RoomKeys(CatalogueFixture([new { Id = "room20", Model = ChildModel }], true)).Contains("room20"), "Extended descriptor");
foreach (var malformed in new[] {
    CatalogueFixture([releaseEntry, releaseEntry]), CatalogueFixture([releaseEntry], true),
    CatalogueFixture([releaseEntry with { Name = "Touchpanel 25" }]),
    CatalogueFixture([releaseEntry with { SerialNumber = "room21" }]),
    CatalogueFixture([new { releaseEntry.Id, releaseEntry.Name, releaseEntry.SerialNumber, Model = "Other" }]),
    CatalogueFixture([new { releaseEntry.Id }]) })
{
    await Reject<InvalidDataException>(() => Task.Run(() => RoomKeys(malformed)));
}
Console.WriteLine("PASS standard and extended catalogues, conflicting model, duplicate ID, mismatched name and serial");
var firstRequest=new PlatformRequest(20,null,[43]);
var fromZero=new FirstInstallFixture(Boot);
var approved=await fromZero.Review(firstRequest);
Check(fromZero.Writes.Count==0,"Review wrote to Home");
await Reject<ReviewException>(()=>fromZero.Execute(approved with{Devices=[]}));
await Reject<ReviewException>(()=>fromZero.Review(firstRequest with{Location=1001}));
await Reject<ReviewException>(()=>fromZero.Review(firstRequest with{Devices=[43,43]}));
await Reject<ReviewException>(()=>fromZero.Review(new(0,"Office",[])));
Check(fromZero.Writes.Count==0,"Invalid review performed changes");
var initialPlacement=await fromZero.Execute(approved);
Check(initialPlacement is {Verified:true,Location:20,Parent:85,Child:86}&&fromZero.Writes.SequenceEqual(["import","parent","configure","child"])&&
    fromZero.Steps.SequenceEqual(["review","catalogue","placement","parent","configured","verified"]),"First installation sequence");
await Reject<ReviewException>(()=>fromZero.Execute(approved));
foreach (var altered in new[] { new FirstInstallFixture(Boot) { ChangeCatalogue = true },
    new FirstInstallFixture(Boot) { ExtraDriver = true } })
{
    await Reject<ReviewException>(() => altered.Execute(approved));
    Check(!altered.Steps.Contains("verified"), "Changed catalogue or duplicate after install");
}
var blankHome=new FirstInstallFixture(Boot){Local="verified",Rooms=[],Devices=[]};
var newInstall=await blankHome.Execute(await blankHome.Review(new(0,"Lounge",[])));
Check(newInstall.Location==25&&blankHome.Writes.SequenceEqual(["room","parent","configure","child"]),"Create first Home room");
var racing=new FirstInstallFixture(Boot){Conflict=true};
await Reject<ReviewException>(()=>racing.Execute(approved));
Check(racing.Writes.SequenceEqual(["import"]),"Racing parent installed");
var failedImport=new FirstInstallFixture(Boot){FailImport=true};
await Reject<IOException>(()=>failedImport.Execute(approved));
Check(failedImport.Steps.SequenceEqual(["review"]),"Import failure continued");
var current = System.Version.Parse(RoomCommissioning.Version);
var localPkg=new DriverInfo{Id="verified",Manufacturer="Neil Colvin",Model=ParentModel,Version=RoomCommissioning.Version,AvailabilityState="LocalByUser"};
Check(PlatformInstall.Catalogue([localPkg])=="verified"&&PlatformInstall.Catalogue([])==null,"Catalogue resolution");
foreach(var bad in new[]{localPkg with{Manufacturer="Other"},localPkg with{Version=new Version(current.Major, current.Minor, current.Build, current.Revision + 1).ToString()},localPkg with{AvailabilityState="Other"}})
    await Reject<ReviewException>(()=>Task.FromResult(PlatformInstall.Catalogue([bad])));
await Reject<ReviewException>(()=>Task.FromResult(PlatformInstall.Catalogue([localPkg,localPkg])));
Check(PlatformInstall.Catalogue([localPkg with { Version = "0.1.000.0006" }]) == null,
    "Older package was treated as current");
Check(!PlatformInstall.Build("0.1.000.0006") && !PlatformInstall.Build(null) && PlatformInstall.Build(version),
    "Installed version check");
Console.WriteLine("PASS bundled parent, new and existing rooms, SDK child events, stale selection, duplicate, import failure and catalogue checks");
// Optional synthetic output of Tests/Installer.cjs. No contact with the processor named in a design.
var rooms=Enumerable.Range(100,9).Select(i=>new RoomTarget(i,Enumerable.Range(i*10,9).ToArray())).ToArray();
if (args.Length!=0)
{
    using var fixture=JsonDocument.Parse(File.ReadAllText(args.Single()));
    var root=fixture.RootElement;
    Check(root.GetProperty("schema").GetString()=="TouchpanelDirect.design.v1" &&
        root.GetProperty("processor").ValueKind==JsonValueKind.Null, "Expected offline installer test data");
    var mapped=root.GetProperty("rooms").EnumerateArray().Select(r=>new RoomTarget(r.GetProperty("id").GetInt32(),
        r.GetProperty("devices").EnumerateArray().Select(d=>d.GetProperty("homeId").GetInt32()).ToArray())).ToArray();
    Check(Encode(rooms)==Encode(mapped),"Unexpected synthetic nine-room fixture");
    rooms=mapped;
    Console.WriteLine("PASS installer nine-room fixture");
}
var ids=rooms.Select(r=>r.Location).ToArray();
string map=Encode(rooms);
static DriverController Host(string settings)
{
    var shell = new EntryPoint().CreateDriverControllerInstance(
        new DriverControllerCreationArgs("test",AppContext.BaseDirectory,new HostLog(),null));
    string root = DriverController.RootControllerId;
    Check(shell.GetFirstConfigurationStep(root).Id=="Settings","Missing SDK configuration step");
    shell.ApplyConfiguration(root,new Dictionary<string,string>{{"RoomMap",settings}});
    Check(shell.GetStatus(root).ToString()=="Running","SDK parent is not running");
    return shell;
}
SessionCredentialTests.Run();
RecordTests.Run();
await DiagnosticsTests.Run();
using var shell=Host(map);
using var driver=Boot(map);
Check(driver.ManagedDevices.Count==9 && driver.SubControllers.Count==9,"SDK registration");
var saved=driver.Configuration.GetAllConfigurationValues().ConfigurationSettings["RoomMap"];
Check(saved==map,"Persistent settings");
var sim=new SimulatedHome(shell,ids,model,version);
await using var client=new ConfigurationClient(sim);
var available=await client.GetManagedChildrenAsync(SimulatedHome.Parent);
Check(available.Children.Count==9,"DevTools discovery");
var installed=new Dictionary<int,int>();
Check(available.Children.All(c=>c.Model==ChildModel) &&
    available.Children.Select(c=>c.Id).Order().SequenceEqual(rooms.Select(t=>t.Key).Order()), "Published SDK identity");
Console.WriteLine("PASS package entry point, parent wizard and SDK child descriptors");

foreach(var r in rooms)
{
    var result=await EnsureAsync(client,SimulatedHome.Parent,r.Location,journal);
    installed.Add(r.Location,result.DeviceId);
    Check(result.State=="Ready","Child not ready");
}
Check(installed.Values.Distinct().Count()==9 && sim.Commissions==9 && sim.Entries==9, "Unexpected commissioning sequence");
Console.WriteLine("PASS 9 rooms, 9 child receipts, 9 configuration entries and ready observations");
foreach (string oldVersion in new[] { "0.1.000.0006", "0.1.000.0007", "0.1.000.0008", "0.1.000.0009", "0.1.000.0010", "0.1.000.0011", "0.1.000.0012", "0.1.000.0013", "0.1.000.0015", "0.1.000.0016", "0.1.000.0017", "0.1.000.0018", "0.1.000.0019", "0.1.000.0020", "0.1.000.0021", "0.1.000.0022", "0.1.000.0023", "0.1.000.0024", "0.1.000.0025", "0.1.000.0026", "0.1.000.0027", "1.0.000.0000", "1.0.000.0001", "9.9.999.9999" })
{
    string priorRoot = journal + "-upgrade-" + oldVersion;
    string priorRoom = ActiveJournal(priorRoot, SimulatedHome.Parent, 100);
    Directory.CreateDirectory(priorRoom);
    foreach (string record in Directory.GetFiles(ActiveJournal(journal, SimulatedHome.Parent, 100)))
    {
        string savedRecord = File.ReadAllText(record).Replace(version, oldVersion, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(priorRoom, Path.GetFileName(record)), savedRecord);
    }
    async Task<ManagedDeviceResult> ObservePrior() =>
        await EnsureAsync(client, SimulatedHome.Parent, 100, priorRoot);
    if (oldVersion == "1.0.000.0001" || System.Version.Parse(oldVersion) > System.Version.Parse(version))
    {
        await Reject<InvalidDataException>(() => ObservePrior());
        continue;
    }
    Check((await ObservePrior()).DeviceId == installed[100], "Prior child identity lost");
    sim.NumericIds = true;
    await Reject<InvalidDataException>(() => ObservePrior());
    sim.NumericIds = false;
    sim.Unloaded = true;
    await Reject<InvalidDataException>(() => ObservePrior());
    sim.Unloaded = false;
    Check(ManagedDeviceCommissioning.ReadRequest(Path.Combine(priorRoom, "request.json")).ParentVersion == oldVersion,
        "Upgrade changed original receipt");
}
Check(sim.Commissions == 9 && sim.Entries == 9, "Upgrade repeated commissioning");
Console.WriteLine($"PASS builds 6–13 and 15–27 receipts on {version}, lost keys, unloaded children and future version rejection");
var original=Probe(driver,rooms);
Check((await client.GetManagedChildrenAsync(41)).Children.Count==9,"Home retains installed descriptors");
Check(original.Distinct().Count()==81,"Independent events");
using var restart=Boot(saved);
using var restoredHost=Host(saved);
sim.Driver=restoredHost;
var childRefs=restart.SubControllers.ToArray();
string reversed=string.Join(";",rooms.Reverse().Select(r=>r.Location+":"+string.Join(",",r.Devices.Reverse())));
restart.Configuration.ApplyConfiguration(new Dictionary<string,string>{{"RoomMap",reversed}});
Check(childRefs.All(c=>restart.SubControllers.Contains(c)) && Probe(restart,rooms).SequenceEqual(original),"Reorder changed targets");
foreach(var r in rooms.Reverse())
    Check((await EnsureAsync(client,SimulatedHome.Parent,r.Location,journal)).DeviceId==installed[r.Location],"Unexpected replacement");
sim.NumericIds=true;
await Reject<InvalidDataException>(()=>RemoveAsync(client,41,100,installed[100],journal));
Check(!Directory.Exists(Path.Combine(ActiveJournal(journal,41,100),"cleanup")), "Started unsafe removal");
Console.WriteLine("PASS refusal to remove a room with a lost managed key");
Check((await EnsureAsync(client,41,100,journal)).DeviceId==installed[100],"Numeric self ID with verified receipt");
sim.Unloaded=true;
await Reject<InvalidDataException>(()=>EnsureAsync(client,41,100,journal));
sim.Unloaded=false;
sim.RoomOffset=1;
await Reject<InvalidDataException>(()=>EnsureAsync(client,41,100,journal));
sim.RoomOffset=0;
await Reject<InvalidOperationException>(()=>EnsureAsync(client,41,100,journal+"-no-numeric-receipt"));
sim.NumericIds=false;
Check(sim.Commissions==9 && sim.Entries==9,"Receipt checks cannot re-commission");
Console.WriteLine("PASS verified numeric self IDs, unloaded children, wrong room and missing receipt");
Check(sim.Commissions==9 && sim.Entries==9,"Commission replay");
Console.WriteLine("PASS 81 SDK event targets, saved settings, restart, reordered map and receipt-based rerun");
foreach(string invalid in new[]{"","0:1","-1:1","1:1,1","1:5;1:6","1:0","1:2147483648"})
{
    try{RoomMap.Parse(invalid);throw new Exception("Accepted "+invalid);}catch(FormatException){}
}
await Reject<InvalidOperationException>(()=>EnsureAsync(client,41,200,journal));
await Reject<InvalidOperationException>(()=>EnsureAsync(client,41,100,journal+"-missing"));
sim.Relocate(installed[100], 9999, "Moved child");
await Reject<InvalidOperationException>(()=>EnsureAsync(client,41,100,journal+"-moved"));
sim.Relocate(installed[100], 100, "Touchpanel 100");
Check(sim.Commissions==9 && sim.Entries==9,"Existing managed key must block duplicate commissioning");
Console.WriteLine("PASS installed descriptors, missing journal and relocated child");
foreach(bool lost in new[]{true,false})
{
    var other=new SimulatedHome(shell,ids,model,version){DropResponse=lost, WrongLocation=!lost};
    await using var another=new ConfigurationClient(other);
    Task Run()=>EnsureAsync(another,41,100,journal+"-failure-"+lost);
    if(lost)await Reject<IOException>(Run);
    else await Reject<InvalidOperationException>(Run);
    await Reject<InvalidDataException>(Run);
    Check(other.Commissions==1,"Unsafe retry");
}
Console.WriteLine("PASS invalid maps, unknown location, existing child, lost reply, mismatched location, no replay");
RoomTarget[] mixed=[new(4,[]),new(5,[9]),new(6,[9,17,18])];
using var unequal=Boot(Encode(mixed));
Check(Probe(unequal,mixed).Count==4,"Shared device IDs");
var added=unequal.SubControllers.ToArray();
unequal.Configuration.ApplyConfiguration(new Dictionary<string,string>{{"RoomMap",Encode(mixed)+";7:8"}});
Check(unequal.SubControllers.Count==4 && added.All(c=>unequal.SubControllers.Contains(c)), "Add room in place");
var denied=unequal.Configuration.ApplyConfiguration(new Dictionary<string,string>{{"RoomMap","4:6"}});
Check(denied.ConfigurationErrorsByItemId.Count>0 && unequal.SubControllers.Count==4,"Unexpected removal");
Console.WriteLine("PASS mixed rooms, shared device IDs, additive expansion, protected removal");
using var large=Boot(Encode(Enumerable.Range(1,12).Select(i=>new RoomTarget(i,Enumerable.Range(i*100,10).ToArray()))));
Check(large.SubControllers.Count==12 && large.SubControllers.All(c=>c.Entity.GetState().Definition.Events.Keys.Count(k=>k.StartsWith("selectDevice"))==10),
    "Unexpected nine-room or nine-device limit");
Console.WriteLine("PASS 12 rooms with 10 selection events each in SDK (capacity only)");
await Reject<InvalidOperationException>(()=>RemoveAsync(client,41,104,installed[105],journal));
sim.Bound=true;
await Reject<InvalidOperationException>(()=>RemoveAsync(client,41,104,installed[104],journal));
sim.Bound=false;
sim.ReadyBound=true;
await Reject<InvalidOperationException>(()=>RemoveAsync(client,41,104,installed[104],journal));
sim.ReadyBound=false;
Console.WriteLine("PASS refusal to remove a child with a programmed readiness event");
var cleanup = await RemoveAsync(client,41,104,installed[104],journal);
Check(cleanup.Removed && cleanup.OtherDevicesPreserved && cleanup.DeviceId==installed[104],"Cleanup ownership");
Check((await client.GetManagedChildrenAsync(41)).Children.Count(d=>d.Id=="room104")==1,"Removed child not discoverable");
for(int i=100; i<109;i++)
    if(i!=104) Check((await EnsureAsync(client,41,i,journal)).DeviceId==installed[i],"Sibling changed");
Console.WriteLine("PASS DevTools receipt-based removal, retained descriptor and eight surviving siblings");
for(int cycle=0;cycle<2;cycle++){
    int old=installed[104];
    installed[104]=(await EnsureAsync(client,41,104,journal)).DeviceId;
    Check(installed[104]!=old,"Expected a new Home instance");
    await Reject<InvalidOperationException>(()=>RemoveAsync(client,41,104,old,journal));
    foreach(var t in rooms)Check((await EnsureAsync(client,41,t.Location,journal)).DeviceId==installed[t.Location],"Room changed");
    if(cycle==0) await RemoveAsync(client,41,104,installed[104],journal);
}
var interrupted=Path.Combine(ActiveJournal(journal,41,104),"cleanup");
Directory.CreateDirectory(interrupted);
await Reject<InvalidDataException>(()=>EnsureAsync(client,41,104,journal));
Check(sim.Commissions==11,"Unexpected replays");
Console.WriteLine("PASS two re-add cycles, stale target, interrupted cleanup, survivor identity");
using var small=Host(Encode(rooms.Take(1)));
var incremental=new SimulatedHome(small,ids,model,version);
await using var incrementalClient=new ConfigurationClient(incremental);
var initial=await EnsureAsync(incrementalClient,41,100,journal+"-expand");
Check(await ExpandAsync(incrementalClient,41,rooms[..1],rooms),"Expansion");
Check(!await ExpandAsync(incrementalClient,41,rooms[..1],rooms) && incremental.MapWrites==1,"Expansion replay");
await Reject<InvalidOperationException>(()=>ExpandAsync(incrementalClient,41,rooms,rooms[..1]));
await Reject<InvalidDataException>(()=>ExpandAsync(incrementalClient,41,rooms[..1],rooms[..2]));
Check((await EnsureAsync(incrementalClient,41,100,journal+"-expand")).DeviceId==initial.DeviceId,"Expansion changed sibling");
Console.WriteLine("PASS bound refusal, direct expansion, stale map, no reconfiguration or repeat write");
// Exercise the installer projection against a real child returned by the simulator.
var children=(await incrementalClient.GetDevicesAsync()).Where(d=>d.ParentDeviceId==41).ToArray();
var names=rooms.ToDictionary(r=>r.Location,r=>(string?)("Test "+r.Location));
var panel=new {Kind="Touchpanel",Room=100,Address="192.0.2.10",IpId="39",ProfileJson="{}"};
string Setup(int location=100) => JsonSerializer.Serialize(new {
    Host="private-host", Certificate="private-pin", Latitude=12.3456, Longitude=98.7654,
    Rooms=new[]{new{Location=location,Label="Study",Source="Player",Panels=JsonSerializer.Serialize(new[]{panel})}}
});
JsonElement ReadSnapshot(string setup,string state,DeviceInfo[] inventory) => JsonSerializer.SerializeToElement(
    PlatformReader.Snapshot(Encode(rooms),setup,"IP39 "+state+" R100 Touchpanel | private-weather",inventory,names),
    new JsonSerializerOptions(JsonSerializerDefaults.Web));
var opened=ReadSnapshot(Setup(),"Ready",children);
var row=opened.GetProperty("rooms").EnumerateArray().Single(r=>r.GetProperty("location").GetInt32()==100);
Check(row.GetProperty("childId").GetInt32()==initial.DeviceId && row.GetProperty("panels")[0].GetProperty("state").GetString()=="Ready","Panel ownership");
Check(!opened.ToString().Contains("private-") && !opened.ToString().Contains("12.3456"),"Unexpected private fields");
var openingRevision=opened.GetProperty("revision").ToString();
var selectedChild = children.Single(c => c.Id == initial.DeviceId);
selectedChild.PropertyValues["inputHistory"] = JsonSerializer.SerializeToElement(
    "IP39 K15+ pass controlMute\nIP39/RF05 K15+ duplicate\nIP38 K1+ orphan");
var diagView = JsonSerializer.SerializeToElement(PlatformReader.Snapshot(
    Encode(rooms), Setup(), "", children, names, true), new JsonSerializerOptions(JsonSerializerDefaults.Web));
var recent = diagView.GetProperty("rooms").EnumerateArray().Single(r => r.GetProperty("location").GetInt32() == 100)
    .GetProperty("panels")[0].GetProperty("recent");
Check(recent.GetArrayLength() == 1 && recent[0].GetString() == "IP39 K15+ pass controlMute" &&
    diagView.GetProperty("revision").GetString() == openingRevision, "History identity or stale profile revision");
Check(!ReadSnapshot(Setup(), "Ready", children).ToString().Contains("controlMute"), "History exposed while disabled");
selectedChild.PropertyValues.Remove("inputHistory");
Console.WriteLine("PASS history only for selected endpoint, disabled readback, revision unchanged");
Check(openingRevision==ReadSnapshot(Setup(),"Waiting",children).GetProperty("revision").ToString(),"Transient panel state");
Check(openingRevision!=ReadSnapshot(Setup(),"Ready",[]).GetProperty("revision").ToString(),"Missing child");
Check(openingRevision!=ReadSnapshot(Setup().Replace("Study","Studio"),"Ready",children).GetProperty("revision").ToString(),"Settings changed");
await Reject<InvalidDataException>(()=>Task.FromResult(ReadSnapshot(Setup(101),"Ready",children)));
Console.WriteLine("PASS platform profile ownership, private settings, connection state, changed configuration and mismatched room");
// Preserve the nested room plan, including settings unknown to this installer.
const string labHost="192.0.2.1",labPin="AA11";
string Template(string name)=>JsonSerializer.Serialize(new{Version=1,Name=name,MainJoin=215,Bindings=new[]{new{Input="D1",Press="Main"}}});
var sample=new Change("assign",41,"revision",100,101,Kind:"Touchpanel",IpId:"39",Address:"192.0.2.10",Profile:Template("One"),Source:"TV");
string ApplyTest(string raw,Change change)=>LiveCommissioning.Patch(raw,change,"Study",labHost,labPin);
var seed=ApplyTest("""{"Host":"192.0.2.1","Certificate":"AA11","Extra":37,"Rooms":[]}""", sample);
var extra=sample with {Location=102,Child=103,Kind="TSR-310",IpId="40",Address="192.0.2.11"};
var appProfile = """
    {"Version":1,"Name":"Generic tablet","MainJoin":215,"Bindings":[{"Input":"D1","Press":"Main"}],
    "Grids":[{"Slot":1,"FirstEvent":7,"Icons":["aabbccddeeff"],"Press":12,"Visible":14,"Graphic":18,"PageSize":1}],
    "Players":[{"Slot":1,"Source":"Player","Outputs":[{"Join":"S10","Field":"Media.State"}],"IconIds":["12"]}]}
    """;
var tablet = sample with { Kind="Go", Address="192.0.2.22", IpId="44", Project="TabletA", Profile=appProfile };
var withGo = ApplyTest(seed, tablet);
Check(ApplyTest(withGo, tablet with { Action="unassign" }) == seed, "Go restore");
await Reject<ReviewException>(() => Task.FromResult(ApplyTest(seed, tablet with { Project="../TabletA" })));
await Reject<ReviewException>(() => Task.FromResult(ApplyTest(seed, tablet with { Profile=appProfile.Replace("S10","S18") })));
Check(LiveCommissioning.ProfileEvents(withGo,100,RoomMap.ADVANCED).Contains("controlApp7") &&
    !LiveCommissioning.ProfileEvents(withGo,100,RoomMap.BASIC).Contains("controlApp7"), "Application visibility");
var launch=LiveCommissioning.Routes([appProfile],["controlApp7"]).Single();
var launchOp=JsonSerializer.SerializeToElement(new { Prompts=new[]{new{Key="id"}} });
Check(launch.Event=="controlApp7" && launch.Key=="App.12" && launch.Slot==1 &&
    LiveCommissioning.Options(launch.Key).SequenceEqual(["launchApplication"]) &&
    (string)LiveCommissioning.Arguments(launchOp,null,"12")!["id"]=="12" &&
    LiveCommissioning.Arguments(launchOp,null,"../12")==null && LiveCommissioning.Arguments(launchOp,null)==null,
    "Application launch binding");
Console.WriteLine("PASS temporary Go assignment, exact removal, bad name, join collision, event visibility and launch binding");
var remoteGroup = sample with { Kind="TSR-302", Address="192.0.2.34", IpId="35", RfIds=["05","06"] };
var sibling = remoteGroup with { Location=102, Child=103, RfIds=["07"] };
var alternate = sibling with { Address="192.0.2.36", IpId="37", RfIds=["05"] };
var groupPlan = ApplyTest(ApplyTest(seed, remoteGroup), sibling);
var gatewayPlan = ApplyTest(groupPlan, alternate);
// Exercise the exact DLL from the verified package with installer output. Do not start its listener.
var gatewayType = assembly.GetType("TouchpanelDirect.PanelBridge", true)!;
var mergedSetup = gatewayPlan.Replace("\"Certificate\":\"AA11\"", "\"Certificate\":\"" + new string('A',64) + "\"");
using (var bridge = (IDisposable)Activator.CreateInstance(gatewayType, BindingFlags.Instance|BindingFlags.NonPublic,
    null, [mergedSetup,"fake","",RoomMap.Parse("100:;102:"),(Action<string>)(_=>{})], null)!)
{
    var endpoints = (Array)gatewayType.GetField("panels", BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(bridge)!;
    Check(endpoints.Length == 5, "Packaged gateway and panel assignments");
}
Console.WriteLine("PASS packaged platform consumed installer plan with five endpoints on two gateways and a wired panel");
var rfSnapshot = JsonSerializer.SerializeToElement(PlatformReader.Snapshot("100:;102:", gatewayPlan,
    "IP35/RF05 GatewayOnline R100 TSR-302, IP37/RF05 Waiting R102 TSR-302", [],
    new Dictionary<int,string?> { [100]="Study", [102]="Other" }));
var rfRooms = rfSnapshot.GetProperty("rooms");
Check(rfRooms[0].GetProperty("panels")[1].GetProperty("state").GetString()=="GatewayOnline" &&
    rfRooms[1].GetProperty("panels")[1].GetProperty("state").GetString()=="Waiting","Gateway status by pair");
var handset = alternate with { RfIds=null, RfId="05", Action="update", Profile=Template("Changed") };
var changedPlan = ApplyTest(gatewayPlan,handset);
Check(changedPlan != gatewayPlan && ApplyTest(changedPlan,handset with {Action="unassign"})==groupPlan,
    "Exactly one remote changed and removed");
foreach (var bad in new[] { sibling with {RfIds=["05"]}, alternate with {RfIds=["06","05"]},
    alternate with {RfIds=["06","06"]}, alternate with {RfIds=["FF"]}, alternate with {RfIds=[]},
    sibling with {RfIds=["08"], IpId="38"}, sibling with {RfIds=["08"], Address="192.0.2.55"},
    sibling with {RfIds=["08"], IpId=sample.IpId, Address=sample.Address}, extra with {RfId="05"} })
    await Reject<ReviewException>(()=>Task.FromResult(ApplyTest(gatewayPlan,bad)));
Console.WriteLine("PASS gateway grouping, readback, targeted update, unassignment, conflicting identities and mixed IP panels");
var firstSite=new Site("Lab",labHost,"local",UtcMinutes:330,Latitude:12.25,Longitude:-34.25);
var oldRooms = new Dictionary<int,string?> { [100] = "Study", [102] = "Family" };
var savedDevices = new DeviceInfo[] { new() { Id = 40, LocationId = 100, Model = "Player", Name = "Player" } };
var savedCommand = new LiveCommissioning.CommandRef(40, "menuButton:up", new() { ["action"] = "Pulse" });
var backup = new LiveCommissioning.MigrationFile(labHost, labPin, RoomCommissioning.Version, 41, 100,
    "100:40;102:", "[]", oldRooms, [new(40, 100, "Player", "Player")],
    [new(100, "controlUp", [savedCommand]), new(102, "controlSource2Digit1", [savedCommand])]);
LiveCommissioning.CheckMigration(backup, labHost, labPin, oldRooms, savedDevices);
foreach (string previous in new[] { "0.1.000.0017", "0.1.000.0020", "0.1.000.0027", "1.0.000.0000" })
    LiveCommissioning.CheckMigration(backup with { Version = previous }, labHost, labPin, oldRooms, savedDevices);
foreach (string unknown in new[] { "1.0.000.0001", "9.9.999.9999" })
{
    await Reject<ReviewException>(() =>
    {
        LiveCommissioning.CheckMigration(backup with { Version = unknown }, labHost, labPin, oldRooms, savedDevices);
        return Task.CompletedTask;
    });
}
if (OperatingSystem.IsWindows())
{
    await Reject<ReviewException>(() =>
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        return LiveCommissioning.Migrate(firstSite with { EnableCommissioning = true },
            new MigrationRequest("utility", 41), CancellationToken.None);
    });
}
await Reject<ReviewException>(() =>
{
    LiveCommissioning.CheckMigration(backup, labHost, "changed", oldRooms, savedDevices);
    return Task.CompletedTask;
});
await Reject<ReviewException>(() =>
{
    LiveCommissioning.CheckMigration(backup, labHost, labPin, oldRooms, []);
    return Task.CompletedTask;
});
var orphanMap = backup with { Map = "100:40,45:basic+Custom1;102:45" };
var filtered = LiveCommissioning.DropUnusedSelections(orphanMap, [45], [45]);
Check(filtered.Map == "100:40:basic+Custom1;102:" && orphanMap.Map.Contains("45"), "Remove only stale selections");
await Reject<ReviewException>(() => Task.FromResult(LiveCommissioning.DropUnusedSelections(orphanMap, [45], [40])));
var bound = orphanMap with { Events = [new(100, RoomMap.EventId(45), [savedCommand])] };
await Reject<ReviewException>(() => Task.FromResult(LiveCommissioning.DropUnusedSelections(bound, [45], [45])));
Console.WriteLine("PASS platform backup, rejected unsupported export, changed identity and protected selection events");
string AtSite(string plan, Change change, Site site)=>LiveCommissioning.Patch(plan,change,"Study",labHost,labPin,site);
var firstPlan=AtSite("[]",sample,firstSite);
var nextPlan=AtSite(firstPlan,extra,firstSite with{UtcMinutes=0,Latitude=null,Longitude=null});
foreach(var raw in new[]{firstPlan,nextPlan}){
    var parsed=JsonSerializer.Deserialize<JsonElement>(raw);
    Check(parsed.GetProperty("UtcMinutes").GetInt32()==330&&parsed.GetProperty("Latitude").GetDouble()==12.25
        &&parsed.GetProperty("Longitude").GetDouble()==-34.25,"First and subsequent assignments retain the site");
}
foreach(var badSite in new[]{firstSite with{Host="192.0.2.2"},firstSite with{UtcMinutes=841},firstSite with{Latitude=null},
    firstSite with{Longitude=null}, firstSite with{Latitude=91},firstSite with{Longitude=-181}})
    await Reject<ReviewException>(()=>Task.FromResult(AtSite("",sample,badSite)));
var dual=ApplyTest(seed,extra);
var revised=ApplyTest(dual,extra with {Action="update",Profile=Template("Revised")});
Check(ApplyTest(revised,extra with {Action="unassign"})==seed,"Round trip preserves untouched room and extension fields");
foreach(var invalid in new[]{extra with{IpId="39"},extra with{Address=sample.Address},extra with{IpId="FF"},
    extra with{Profile="{}"},sample with{Action="update",Address="192.0.2.120"},sample with{Action="unassign"}})
    await Reject<ReviewException>(()=>Task.FromResult(ApplyTest(seed,invalid)));
await Reject<ReviewException>(()=>Task.FromResult(ApplyTest(seed.Replace("AA11","BB22"),extra)));
Console.WriteLine("PASS panel assignment, profile replacement, unassignment, duplicate endpoints, stale identity and certificate checks");
// Actual event generation and command comparison use the same code as the installer.
var manySources = JsonSerializer.Serialize(new
{
    Sources = Enumerable.Range(1, 32).Reverse().Select(i => new { Slot = i, Bank = i }),
    Bindings = new[] { new { Press = "Right" }, new { Press = "Digit0" }, new { Press = "Mute" } }
});
var manyRoutes = LiveCommissioning.Routes([manySources, manySources], ["controlRight", "controlMute"]);
Check(manyRoutes.Length == 65, "Expected 32 independent pairs and one shared mute");
foreach (int bank in Enumerable.Range(1, 32))
{
    string prefix = "controlSource" + bank;
    Check(manyRoutes.Contains(new LiveCommissioning.Route(bank == 1 ? "controlRight" : prefix + "Right", bank, "Right")) &&
          manyRoutes.Contains(new LiveCommissioning.Route(prefix + "Digit0", bank, "Digit0")), "Wrong bank " + bank);
}
Console.WriteLine("PASS 32 independent installer banks across reordered profiles");
var actionFixture=JsonSerializer.Serialize(new{
    Sources=new object[]{new{Slot=1,Bank=1,Controls=new[]{new{Action="Local.AppSwitcher",Target="Custom7"}}},
        new{Slot=2,Bank=2,Controls=new[]{new{Action="Last",Target="Back"}}}},
    Bindings=new[]{"Right","Right","Mute","Digit1","Local.AppSwitcher","Last","Main","PowerOff","Route.2"}
        .Select(press=>new{Press=press})
});
var routes=LiveCommissioning.Routes([actionFixture,actionFixture],["controlRight","controlMute","controlCustom7"]);
Check(routes.Length==7&&routes.Contains(new LiveCommissioning.Route("controlCustom7",1,"Local.AppSwitcher"))&&
    routes.Contains(new LiveCommissioning.Route("controlSource2Back",2,"Back"))&&
    routes.Contains(new LiveCommissioning.Route("controlMute",0,"Mute"))&&
    routes.Count(r=>r.Key=="Right")==2,"Action alias and repeated panel events");
var visibilityPlan = JsonSerializer.Serialize(new { Rooms = new[] { new { Location = 20,
    Panels = JsonSerializer.Serialize(new[] { new { ProfileJson = actionFixture }, new { ProfileJson = manySources } }) } } });
var important = LiveCommissioning.ProfileEvents(visibilityPlan, 20, RoomMap.BASIC);
var allMapped = LiveCommissioning.ProfileEvents(visibilityPlan, 20, RoomMap.ADVANCED);
Check(important.Count == 34 && important.Contains("controlSource2Back") && important.Contains("controlMute") &&
    !important.Contains("controlCustom7") && allMapped.Contains("controlCustom7") && allMapped.Contains("controlSource32Digit0"),
    "Essential controls, button aliases and profile union");
var savedControls = LiveCommissioning.Retain(new Dictionary<string,string> {
    ["controlCustom7"]="Complete", ["controlSource2Back"]="Complete", ["controlSource2Digit0"]="Incomplete",
    ["controlSource32Digit0"]="Unprogrammed", ["controlCustom8"]="Future" }, important);
Check(savedControls=="Custom7,Custom8,Source2Digit0", "Dropped nonempty programming or kept empty control");
var targetMode = new RoomTarget(20, [51], RoomMap.BASIC, savedControls);
var decoded = RoomMap.Parse(Encode([targetMode])).Single();
Check(decoded.Mode == RoomMap.BASIC && decoded.Retained == savedControls &&
    LiveCommissioning.VisibleEvents(visibilityPlan, targetMode).Count == 37, "Event visibility persistence");
Console.WriteLine("PASS Basic and Advanced union, retained complete, partial and unknown programming");
var digitOp=JsonSerializer.SerializeToElement(new{Prompts=new[]{new{Key="value"},new{Key="action"}}});
var digitArgs=LiveCommissioning.Arguments(digitOp,1)!;
Check(digitArgs["action"].Equals("Pulse")&&digitArgs["value"].Equals(1)&&
    LiveCommissioning.Arguments(digitOp,null)==null,"Only known Home arguments");
var wanted=new LiveCommissioning.Assignment("controlSource2Digit1",2,55,"numericKeypad:number",1,"Matched");
var stepSample=new{Type="Command",Target=new{Id=55},Operation=new{Id="numericKeypad:number"},
    Arguments=new object[]{new{Key="action",Value="Pulse"},new{Key="value",Value=1}}};
var rightStep=JsonSerializer.SerializeToElement(new{Steps=new[]{stepSample}});
Check(LiveCommissioning.SameStep(rightStep,wanted,digitArgs)&&
    !LiveCommissioning.SameStep(rightStep,wanted with{Target=56},digitArgs)&&
    !LiveCommissioning.SameStep(rightStep,wanted,LiveCommissioning.Arguments(digitOp,2)!)&&
    !LiveCommissioning.SameStep(JsonSerializer.SerializeToElement(new{Steps=new[]{stepSample,stepSample}}),wanted,digitArgs),
    "Different target, digit or custom sequence cannot match");
Console.WriteLine("PASS banked controls, aliases, multiple panels, pulse arguments and existing action protection");
static byte[] FixtureVtz(string model="TSW-760",string? extra=null,string? skip=null)
{
    using var ms=new MemoryStream();
    using(var zip=new ZipArchive(ms,ZipArchiveMode.Create,true)){
        foreach(var name in new[]{"Study.vtx","~.Manifest.dat","~.FileInfo.dat","swf/SmartGraphics.swf",
            "XPanel.ini","swf/Environment.xml",extra}){
            if(name==null||name==skip)continue;
            using var stream=zip.CreateEntry(name).Open();
            stream.Write(System.Text.Encoding.UTF8.GetBytes(name=="swf/Environment.xml"
                ?"<Project><PanelType>"+model+"</PanelType></Project>":"sample"));
        }
    }
    return ms.ToArray();
}
Check(PanelArchive.Inspect(FixtureVtz("TSW-560P")).Model=="TSW-560P","Portrait package model");
var sampleVtz=FixtureVtz();
var archiveInfo=PanelArchive.Inspect(sampleVtz);
await PanelTransferTests.Test(sampleVtz, archiveInfo);
var portraitFixture = FixtureVtz("TSW-560P");
await PanelTransferTests.Test(portraitFixture, PanelArchive.Inspect(portraitFixture));
Check(archiveInfo.Project=="Study"&&archiveInfo.Entries.Length==6&&
    archiveInfo.Hash==Convert.ToHexString(SHA256.HashData(sampleVtz))&&
    archiveInfo.Entries.First().Hash==Convert.ToHexString(SHA256.HashData("sample"u8)),"VTZ fingerprints");
foreach(var badVtz in new[]{Array.Empty<byte>(),FixtureVtz("TSW-752"),FixtureVtz("TSW-560"),FixtureVtz(skip:"swf/Environment.xml"),
    FixtureVtz(extra:"../project"),FixtureVtz(extra:"Other.vtx"),FixtureVtz(extra:"archive.vtz"),
    FixtureVtz(extra:"xpanel.INI"),FixtureVtz(skip:"~.Manifest.dat")})
    await Reject<ReviewException>(()=>Task.FromResult(PanelArchive.Inspect(badVtz)));
Console.WriteLine("PASS VTZ project, hashes, model, required files, names, traversal and duplicates");
Console.WriteLine("Offline receipts "+journal);
