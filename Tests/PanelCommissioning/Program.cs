// Copyright (c) 2026 Neil Colvin. See LICENSE.
// Test adapter only. All TCP traffic stays on loopback.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crestron.DeviceDrivers.EntityModel;
using TouchpanelDirect;
using TouchpanelDirect.Runtime;

const int join = 12;
static void Check(bool ok,string why){if(!ok) throw new InvalidOperationException(why);}
using var platform = new Platform(new DriverControllerCreationArgs("offline",AppContext.BaseDirectory,new HostLog(),null));
var roomIds = Enumerable.Range(100,9).ToArray();
platform.Configuration.ApplyConfiguration(new Dictionary<string,string>{
    ["RoomMap"]=string.Join(";",roomIds.Select(r=>$"{r}:{r*10},9000"))});
var children=platform.SubControllers.Select(c=>(Room)c.Entity).ToDictionary(r=>r.Map.Location);
var events=new System.Collections.Concurrent.ConcurrentQueue<string>();
foreach(var room in children.Values)
    room.EventRaised+=(_,e)=>events.Enqueue(e.ControllerId+"/"+e.Event.EventId);

static PanelSpec Profile(int room,int i)
{
    var profile=JsonSerializer.Serialize(new{Version=1,Name="Trial",StatusJoin=1,
        Sources = new object[] { new { Slot = 1, Bank = 1 },
            new { Slot = 3, Bank = 3, ControlOnly = true, PageJoin = 223, Name = "Test player" } },
        Bindings=new[]{new{Input="D12",Press="SelectSource"},new{Input="D13",Press="Custom1"},new{Input="D403",Press="Route.3"}}});
    var site=new Installation("192.0.2.11",room,"Room "+room,"Source",0,null,null,profile);
    string list=JsonSerializer.Serialize(new[]{new{Kind=i%2==0?"TSR-310":"Touchpanel",Address="127.0.0."+(i+2),
        IpId=(0x40+i).ToString("X2"), Room=room, ProfileJson=profile}});
    return PanelSpec.LoadPlatform(site,list).Single();
}

var specs=roomIds.Select(Profile).ToArray();
var off = new MediaView("Room Off", 0);
var apple = new MediaView("Apple", 1);
var localPanel = new PanelConnection(specs[1], null);
var secondPanel = new PanelConnection(specs[1], null);
Check(localPanel.Command("Route.3", off, 0, "SelectSource") == "Inactive", "Local selection sent a room command");
Check(localPanel.Display(off).PageSlot == 3 && secondPanel.Display(off).PageSlot == 0, "Local page leaked");
Check(localPanel.Command("Left", off, 0, "SelectSource") == "Source3Left", "Wrong control bank");
Check(localPanel.Command("TogglePower", off, 0, "SelectSource") == "Main", "Local power woke room");
Check(localPanel.Display(off) == off, "Off page lost");
localPanel.Command("Route.3", off, 0, "SelectSource");
Check(localPanel.Display(apple) == apple, "External selection failed");
localPanel.Command("Route.3", apple, 1, "PowerOff");
Check(localPanel.Command("Main", apple, 1, "PowerOff") == "Main" && localPanel.Display(apple) == apple, "Home failed");
localPanel.Command("Route.3", apple, 1, "PowerOff");
Check(localPanel.Command("SelectSource", apple, 1, "PowerOff") == "SelectSource" && localPanel.Display(apple) == apple, "Route lost");
localPanel.Command("Route.3", apple, 1, "PowerOff");
Check(localPanel.Display(off) == off, "External off failed");
Console.WriteLine("PASS isolated control page, bank, Home, external changes, power and routing");
var peers=new System.Collections.Concurrent.ConcurrentDictionary<int,string>();
var counters=new System.Collections.Concurrent.ConcurrentDictionary<int,int>();
Action<int> notify = _ => { };
using var hub=new PanelHub(_=>{}, spec=>{
    int r=spec.Site.RoomId;
    return new MediaView($"Room{r}-{counters.GetValueOrDefault(r)}",1);
},()=>null,(c,key,down,action)=>{
    if(!down||action is not ("SelectSource" or "Custom1"))return "ignored";
    var r=c.Spec.Site.RoomId;
    if(children[r].SelectDevice(action=="Custom1"?9000:r*10))
    {
        counters.AddOrUpdate(r,1,(_,n)=>n+1);
        notify(c.Spec.Id);
    }
    return action;
},IPAddress.Loopback,0,0,ep=>peers[ep.Port]);
notify = hub.Changed;
hub.ControlUnavailable = (_, _) => false;
using var adapterHistory = new InputHistory((_, _) => { });
hub.Capture = _ => adapterHistory;
hub.Configure(specs);
static void Until(TcpClient client,string hex){
    var s=client.GetStream();
    var header=new byte[3];
    for(int i=0;i<60;i++){
        s.ReadExactly(header);
        var data=new byte[3+256*header[1]+header[2]];
        header.CopyTo(data,0);s.ReadExactly(data,3,data.Length-3);
        if(BitConverter.ToString(data).Contains(hex))return;
    }
    throw new Exception("Expected feedback "+hex);
}
static void Text(TcpClient client,string s)=>Until(client,BitConverter.ToString(Encoding.ASCII.GetBytes(s)));
static void Send(TcpClient client,params byte[] bytes)=>client.GetStream().Write(bytes);
TcpClient Open(int i){
    var panel=new TcpClient(new IPEndPoint(IPAddress.Loopback,0)){ReceiveTimeout=5000,SendTimeout=2500,NoDelay=true};
    peers[((IPEndPoint)panel.Client.LocalEndPoint!).Port]=specs[i].Address;
    panel.Connect(IPAddress.Loopback,hub.BoundPort);
    Until(panel,"0F-00-01-02");
    var sign=new byte[14];sign[0]=10;sign[2]=11;sign[4]=(byte)specs[i].Id;
    Send(panel,sign);Until(panel,"02-00-04-00-00-00-03");
    Send(panel,5,0,5,0,0,2,3,0);
    Send(panel,5,0,9,0,0,6,3,34,5,0,0,0);
    Text(panel,$"Room{roomIds[i]}-{counters.GetValueOrDefault(roomIds[i])}");
    return panel;
}
var clients=new List<TcpClient>();
try{
    for(int i=0;i<specs.Length;i++)clients.Add(Open(i));
    foreach(int n in new[]{join,join+1}){
        Parallel.For(0,clients.Count,i=>{
            var p=clients[i];
            Send(p,5,0,6,0,0,3,0,(byte)(n-1),0);
            Send(p,5,0,6,0,0,3,0,(byte)(n-1),128);
            Text(p,$"Room{roomIds[i]}-{n-join+1}");
        });
        var expected=roomIds.Select(r=>$"room{r}/selectDevice{(n==join?r*10:9000)}").Order();
        Check(events.Order().SequenceEqual(expected),"incorrect child events");
        events.Clear();
    }
    clients[3].Dispose();clients[3]=Open(3);
    Check(events.IsEmpty&&children.Count==9,"reconnected with unexpected events");
    Console.WriteLine("PASS 9 loopback sessions, 18 isolated child events, per-room serial feedback and one reconnect.");
}finally{foreach(var c in clients)c.Dispose();}



// Validate the listener embedded in the actual merged platform DLL, independent of the adapter above.
hub.Dispose();
var testBanks = Enumerable.Range(1, 9).Concat(new[] { 10, 32 }).ToArray();
var testSources = new List<object> { new { Slot = 1, Bank = 0 } };
var testKeys = new List<object>
{
    new { Input = "D12", Press = "Custom1" },
    new { Input = "D422", Press = "Guide", When = "Active" },
    new { Input = "D473", Press = "Right", When = "Active" },
    new { Input = "D472", Press = "Left", When = "Active" }
};
foreach (int bank in testBanks.Reverse())
{
    int slot = bank == 1 ? 11 : bank;
    testSources.Add(new { Slot = slot, Bank = bank, Name = "Test " + bank, PageJoin = 220 + bank, ControlOnly = true });
    testKeys.Add(new { Input = "D" + (400 + bank), Press = "Route." + slot });
}
var demoProfile = JsonSerializer.Serialize(new { Version = 1, Name = "CIP test", StatusJoin = 1, Sources = testSources, Bindings = testKeys });
var testPlan=JsonSerializer.Serialize(new{Host="127.0.0.2",Certificate=new string('A',64),
    Rooms=roomIds.Select((r,i)=>new{Location=r,Label="Room "+r,Source="Player",
    Panels=JsonSerializer.Serialize(new[]{new{Kind="Touchpanel",Room=r,Address="127.0.0."+(10+i),IpId=(0x40+i).ToString("X2"),ProfileJson=demoProfile}})})});
string roomMap=string.Join(";",roomIds.Select(r=>$"{r}:{r*10},9000"));
string Profiles(string mode) => string.Join(";", roomIds.Select(r => $"{r}:{r*10},9000:{mode}"));
var settings=new Dictionary<string,string>{{"RoomMap",Profiles("advanced")},{"PanelSetup",testPlan},{"WebToken","loopback-only"}};
platform.Configuration.ApplyConfiguration(settings);
Check(children.Values.All(r => r.GetState().Definition.EventMetadata["controlCustom1"].Programmable), "Advanced custom visibility");
int changes = 0;
var one = children[100];
one.DefinitionChanged += (_,_) => changes++;
var all = one.GetState().Definition.Events.Keys.Order().ToArray();
Check(all.Length == 36 && !all.Contains("controlSource4Digit3"), "Expected 34 mapped controls and two selections");
settings["RoomMap"] = Profiles("basic");
platform.Configuration.ApplyConfiguration(settings);
var basic = one.GetState().Definition;
Check(all.SequenceEqual(basic.Events.Keys.Order()) && !basic.EventMetadata["controlCustom1"].Programmable &&
    basic.EventMetadata["controlSource32Right"].Programmable && changes == 1, "Basic visibility or IDs");
platform.Configuration.ApplyConfiguration(settings);
Check(changes == 1 && platform.SubControllers.Any(c => ReferenceEquals(c.Entity, one)), "Room recreated or redundant notification");
Console.WriteLine("PASS Advanced to Basic kept 36 event IDs and changed only programming visibility");
Console.WriteLine(platform.PanelStatus);
Check(platform.PanelStatus.Contains("IP40"),"No listener");
events.Clear();
var sockets=new List<TcpClient>();
try{
 for(int i=0;i<9;i++){
    var p=new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0."+(10+i)),0)){ReceiveTimeout=3500,NoDelay=true};sockets.Add(p);
    p.Connect(IPAddress.Loopback,49483);
    Until(p,"0F-00-01-02");
    var sign=new byte[i%2==0?14:216];sign[0]=(byte)(i%2==0?10:0x26);sign[2]=(byte)(sign.Length-3);sign[4]=(byte)(0x40+i);
    Send(p,sign);Until(p,"02-00-04-00-00-00-03");
    Send(p,5,0,5,0,0,2,3,0);
    Send(p,5,0,9,0,0,6,3,34,5,0,0,0);
    Send(p,5,0,6,0,0,3,0,11,0);
    Send(p,5,0,6,0,0,3,0,11,128);
 }
 SpinWait.SpinUntil(()=>events.Count>=9,3500);
 Check(events.Order().SequenceEqual(roomIds.Select(r=>$"room{r}/controlCustom1").Order()),"Wrong platform dispatch "+platform.PanelStatus);
  Console.WriteLine("PASS 9 hidden custom events were still dispatched");
 settings["RoomMap"] = Profiles("basic").Replace("100:1000,9000:basic","100:1000,9000:basic+Custom1");
 platform.Configuration.ApplyConfiguration(settings);
 Check(changes == 2 && one.GetState().Definition.EventMetadata["controlCustom1"].Programmable &&
     !children[101].GetState().Definition.EventMetadata["controlCustom1"].Programmable, "Room retention leaked");
 Console.WriteLine("PASS retained assignment stays programmable in Basic for that room only");
 settings["RoomMap"] = Profiles("advanced");
 platform.Configuration.ApplyConfiguration(settings);
 Check(changes == 2 && one.GetState().Definition.EventMetadata["controlCustom1"].Programmable &&
     all.SequenceEqual(one.GetState().Definition.Events.Keys.Order()), "Advanced restore");
 Console.WriteLine("PASS same room IDs and listener after restoring Advanced");
 events.Clear();
 void PressButton(TcpClient panel, int digital)
 {
     int index = digital - 1;
     Send(panel, 5, 0, 6, 0, 0, 3, 0, (byte)index, (byte)(index >> 8));
     Send(panel, 5, 0, 6, 0, 0, 3, 0, (byte)index, (byte)((index >> 8) | 128));
 }
 PressButton(sockets[0], 403);
 PressButton(sockets[1], 473);
 PressButton(sockets[0], 422);
 PressButton(sockets[0], 473);
 PressButton(sockets[0], 472);
 SpinWait.SpinUntil(() => events.Count >= 3, 3500);
 Check(events.SequenceEqual(new[] { "room100/controlSource3Guide", "room100/controlSource3Right", "room100/controlSource3Left" }),
     "Unexpected local dispatch " + string.Join(",", events) + " " + platform.PanelStatus);
 Console.WriteLine("PASS packaged controls-only selector, Guide, Right and Left on one of nine connections");
 events.Clear();
 for (int step = 0; step < testBanks.Length; step++)
 {
     var expected = new List<string>();
     for (int i = 0; i < sockets.Count; i++)
     {
         int bank = testBanks[(step + i) % testBanks.Length];
         string prefix = "room" + roomIds[i] + "/control" + (bank == 1 ? "" : "Source" + bank);
         PressButton(sockets[i], 400 + bank);
         PressButton(sockets[i], 473);
         PressButton(sockets[i], 472);
         expected.Add(prefix + "Right");
         expected.Add(prefix + "Left");
     }
     SpinWait.SpinUntil(() => events.Count >= expected.Count, 5000);
     foreach (int id in roomIds)
     {
         string roomPrefix = "room" + id + "/";
         Check(events.Where(e => e.StartsWith(roomPrefix)).SequenceEqual(expected.Where(e => e.StartsWith(roomPrefix))),
             "Crossed or missing room control at step " + step + " " + string.Join(",", events));
     }
     Check(events.Count == expected.Count, "Unexpected extra event");
     events.Clear();
 }
 Console.WriteLine("PASS packaged 9 rooms x 11 banks, 198 ordered child controls including 10 and 32");
}finally{foreach(var socket in sockets)socket.Dispose();}
