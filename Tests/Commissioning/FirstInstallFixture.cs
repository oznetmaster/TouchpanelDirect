// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using TouchpanelDirect;
using TouchpanelDirect.Setup;
using RC=TouchpanelDirect.Setup.RoomCommissioning;

internal sealed class FirstInstallFixture(Func<string,Platform> boot):PlatformInstall.IHome
{
    internal FirstRoom[] Rooms=[new(20,"Office")];
    internal DeviceInfo[] Devices=[new(){Id=43,Model="Source",LocationId=20}];
    internal string? Local;
    internal bool Conflict,FailImport,ChangeCatalogue,ExtraDriver;
    internal List<string> Writes=[];
    internal List<string> Steps=[];
    Platform? platform;
    public Task<PlatformInstall.View> Read()=>Task.FromResult(new PlatformInstall.View(Rooms,Devices,Local));
    public Task<string> Import(){
        Writes.Add("import");
        if(FailImport)throw new IOException("Simulated import failure");
        if(Conflict)Devices=[..Devices,new(){Id=81,Model=RC.ParentModel}];
        Local="verified";
        return Task.FromResult(Local);
    }
    public Task<int> CreateRoom(string name){
        Writes.Add("room");Rooms=[..Rooms,new(25,name)];return Task.FromResult(25);
    }
    public Task<DriverInstanceReady> Install(string catalogue,int room){
        if(catalogue!="verified"||!Rooms.Any(r=>r.Id==room))throw new Exception("Unexpected install destination");
        Writes.Add("parent");
        Devices=[..Devices,new(){Id=85,LocationId=room,Model=RC.ParentModel}];
        return Task.FromResult(new DriverInstanceReady(85,RC.ParentModel,RC.Version,"Installed"));
    }
    public Task Configure(int parent,string map){
        Writes.Add("configure");platform=boot(map);return Task.CompletedTask;
    }
    public Task<int> Place(int parent,int room){
        var key="room"+room;
        if(platform!.SubControllers.Single().ControllerId!=key)throw new Exception("Wrong descriptor");
        Writes.Add("child");
        Devices=[..Devices,new(){Id=86,LocationId=room,ParentDeviceId=parent,ManagedDeviceId=key,Model=RC.ChildModel}];
        return Task.FromResult(86);
    }
    public Task Verify(int parent,int room,int child,string map){
        if(!platform!.Online||child!=86||!((Room)platform.SubControllers.Single().Entity).GetState().Definition
            .Events.Keys.Where(x=>x.StartsWith("selectDevice")).Order().SequenceEqual(RoomMap.Parse(map).Single().Devices.Select(RoomMap.EventId).Order()))
            throw new Exception("Display event mismatch");
        if (ChangeCatalogue)
            Local = "replacement";
        if (ExtraDriver)
            Devices = [..Devices, new() { Id = 90, Model = RC.ParentModel }];
        platform.Dispose();
        return Task.CompletedTask;
    }
    public async Task<PlatformRequest> Review(PlatformRequest request){
        var plan=PlatformInstall.Plan(request,await Read(),"site");
        return request with{Review=plan.Review};
    }
    public Task<PlatformResult> Execute(PlatformRequest req)=>PlatformInstall.Commission(this,req,"site","run",(step,_)=>Steps.Add(step));
}
