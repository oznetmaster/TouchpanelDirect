// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using RC=TouchpanelDirect.Setup.RoomCommissioning;

namespace TouchpanelDirect.Setup;

internal sealed record PlatformRequest(int Location,string? Name,int[]? Devices,string? Review=null);
internal sealed record FirstRoom(int Id,string Name);
internal sealed record PlatformReview(string Review,string Room,bool Create,int Events,string Version,string Digest,bool Import);
internal sealed record PlatformResult(string Run,int Location,int Parent,int Child,bool Verified=true);

// The parent requires a nonempty room map at first configuration. Install and place
// one child under a single lease, recording every irreversible boundary before proceeding.
internal static class PlatformInstall
{
    internal const string Hash="6A44A58297C43352D93319F1DF20B7727744D50F8EE27998E637B14A7D9027B2";
    internal const string Manufacturer="Neil Colvin";
    internal const string GuidText="3378d368-ccd0-46df-b198-6b3ac9379d9a";
    internal static bool Build(string? s)=>Version.TryParse(s,out var v)&&v==Version.Parse(RC.Version);
    internal static void Need(bool ok,string why){if(!ok)throw new ReviewException(why);}

    internal static void Inspect(string path,Stream input){
        Need(Convert.ToHexString(SHA256.HashData(input))==Hash,"The bundled package differs from the verified build. Repair the installer.");
        var p=DriverDeployment.Inspect(path);
        Need(p.Model==RC.ParentModel&&p.Manufacturer==Manufacturer&&Build(p.Version)&&Guid.Parse(p.DriverId)==Guid.Parse(GuidText),
            "Unexpected platform manifest.");
    }

    internal static void Empty(IEnumerable<DeviceInfo> devices){
        Need(!devices.Any(d=>d.Model is RC.ParentModel or RC.ChildModel or "Office TSR-302 Direct" || d.Name==RC.ParentModel),
            "Touchpanel Direct or a legacy installation already exists. Refresh and review it instead of adding another platform.");
    }

    internal static string? Catalogue(IEnumerable<DriverInfo> drivers){
        var local=drivers.Where(x=>string.Equals(x.Model,RC.ParentModel,StringComparison.OrdinalIgnoreCase)).ToArray();
        Need(local.All(x=>x.Manufacturer==Manufacturer&&x.AvailabilityState=="LocalByUser"&&
            Version.TryParse(x.Version,out var v)&&v<=Version.Parse(RC.Version)),
            "Conflicting platform package in Home. Check its manufacturer, source and version.");
        var same=local.Where(x=>Build(x.Version)).ToArray();
        Need(same.Length<2&&same.All(d=>!string.IsNullOrWhiteSpace(d.Id)),"Ambiguous catalogue entries. Inspect Home before installing.");
        return same.SingleOrDefault()?.Id;
    }

    internal sealed record View(FirstRoom[] Rooms,DeviceInfo[] Inventory,string? CatalogueId);
    internal static PlatformReview Plan(PlatformRequest request,View view,string identity){
        Empty(view.Inventory);
        var rooms=view.Rooms.Where(r=>r.Id>0&&r.Id!=1001).ToArray();
        var name=request.Name?.Trim()??"";
        if(request.Location==0){
            Need(name.Length is >0 and <=50&&!name.Any(char.IsControl)&&
                !view.Rooms.Any(r=>string.Equals(r.Name,name,StringComparison.OrdinalIgnoreCase)),
                "Enter a unique new Home room name.");
        }else{
            Need(name.Length==0&&rooms.Count(r=>r.Id==request.Location)==1,"Select an existing Home room.");
            name=rooms.Single(r=>r.Id==request.Location).Name;
        }
        var ids=request.Devices??[];
        Need(ids.Distinct().Count()==ids.Length&&ids.All(i=>i>0&&view.Inventory.Any(d=>d.Id==i&&rooms.Any(r=>r.Id==d.LocationId))),
            "Review the selected Home devices.");
        var snapshot=new{identity,Hash,view.CatalogueId,request.Location,name,ids=ids.Order(),
            rooms=view.Rooms.OrderBy(r=>r.Id),devices=view.Inventory.OrderBy(d=>d.Id).Select(d=>new{d.Id,d.Name,d.Model,d.LocationId,d.ParentDeviceId,d.ManagedDeviceId})};
        string review=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot)));
        return new(review,name,request.Location==0,ids.Length,RC.Version,Hash,view.CatalogueId==null);
    }

    internal interface IHome {
        Task<View> Read();
        Task<string> Import();
        Task<int> CreateRoom(string name);
        Task<DriverInstanceReady> Install(string catalogue,int room);
        Task Configure(int parent,string map);
        Task<int> Place(int parent,int room);
        Task Verify(int parent,int room,int child,string map);
    }
    internal static async Task<PlatformResult> Commission(IHome home,PlatformRequest req,string identity,string run,Action<string,object> record){
        var before=await home.Read();
        var plan=Plan(req,before,identity);
        Need(req.Review==plan.Review,"The installation or selection changed. Review again.");
        record("review",new{plan,req.Location,req.Devices});
        string catalogue=before.CatalogueId??await home.Import();
        record("catalogue",new{catalogue});
        var current=await home.Read();
        Need(current.CatalogueId==catalogue&&Plan(req,current with{CatalogueId=before.CatalogueId},identity)==plan,
            "Home changed during package preparation. Refresh before continuing.");
        int room=plan.Create?await home.CreateRoom(plan.Room):req.Location;
        Need(room>0&&room!=1001,"Home did not create the requested room.");
        string map=RC.Encode([new(room,req.Devices??[],RoomMap.BASIC)]);
        record("placement",new{room,map});
        var latest=await home.Read();
        Empty(latest.Inventory);
        Need(latest.CatalogueId==catalogue&&latest.Rooms.Any(r=>r.Id==room&&r.Name==plan.Room)&&
            (!plan.Create||!before.Rooms.Any(r=>r.Id==room))&&
            Plan(req,plan.Create?latest with{Rooms=latest.Rooms.Where(r=>r.Id!=room).ToArray()}:latest,identity)
            ==Plan(req,before with{CatalogueId=catalogue},identity),"Home changed before platform placement.");
        var parent=await home.Install(catalogue,room);
        record("parent",parent);
        Need(parent.Action=="Installed"&&parent.Model==RC.ParentModel&&Build(parent.Version)&&parent.DeviceId>0&&
            !before.Inventory.Any(d=>d.Id==parent.DeviceId),"Unexpected platform identity. Inspect Home before proceeding.");
        await home.Configure(parent.DeviceId,map);
        record("configured",new{parent.DeviceId,map});
        int child=await home.Place(parent.DeviceId,room);
        Need(child>0&&child!=parent.DeviceId&&!before.Inventory.Any(d=>d.Id==child),"Unexpected child identity.");
        await home.Verify(parent.DeviceId,room,child,map);
        var after=await home.Read();
        Need(after.CatalogueId==catalogue,"The catalogue changed during commissioning.");
        Empty(after.Inventory.Where(d=>d.Id!=parent.DeviceId&&d.Id!=child));
        Need(after.Inventory.Length==before.Inventory.Length+2&&before.Inventory.All(d=>after.Inventory.Any(x=>x.Id==d.Id&&
            d.Model==x.Model&&d.LocationId==x.LocationId&&d.ParentDeviceId==x.ParentDeviceId&&d.ManagedDeviceId==x.ManagedDeviceId))&&
            after.Inventory.Any(d=>d.Id==parent.DeviceId&&d.Model==RC.ParentModel&&d.LocationId==room)&&
            after.Inventory.Any(d=>d.Id==child&&d.Model==RC.ChildModel&&d.LocationId==room&&d.ParentDeviceId==parent.DeviceId&&d.ManagedDeviceId=="room"+room),
            "Check device identities after installation.");
        var result=new PlatformResult(run,room,parent.DeviceId,child);
        record("verified",result);
        return result;
    }
}

internal static partial class LiveCommissioning
{
    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private sealed class FirstInstall(ConfigurationClient client,Site site,NetworkCredential credentials,string fingerprint,
        string package,string root,string dir,CancellationToken ct):PlatformInstall.IHome
    {
        public async Task<PlatformInstall.View> Read(){
            var all=(await client.GetDevicesAsync(ct)).ToArray();
            // Read is also used after commissioning. Plan and the last pre-write check enforce absence.
            var rooms=(await client.GetLocationsAsync(ct)).Where(r=>r.Category=="Room")
                .Select(r=>new FirstRoom(r.Id,r.Name??"")).ToArray();
            var catalogue=PlatformInstall.Catalogue(await client.GetDriversAsync(RC.ParentModel,ct));
            return new(rooms,all,catalogue);
        }
        public async Task<string> Import(){
            var imported=await DriverDeployment.DeployAsync(client,site.Host,credentials,fingerprint,package,TimeSpan.FromSeconds(110),ct);
            Require(imported.Available&&string.Equals(imported.Sha256,PlatformInstall.Hash,StringComparison.OrdinalIgnoreCase),
                "Package import was not verified.");
            return imported.CatalogueId;
        }
        public async Task<int> CreateRoom(string name){
            var created=await client.CreateRoomAsync(name,TimeSpan.FromSeconds(30),ct);
            Require(created.Created,"Room already exists. Refresh first.");
            return created.Room.Id;
        }
        public async Task<DriverInstanceReady> Install(string catalogue,int room){
            var d=await client.GetDriverAsync(catalogue,ct);
            Require(d!=null&&PlatformInstall.Catalogue([d])==catalogue,"Recheck the Home catalogue.");
            return await DriverInstanceLifecycle.EnsureAsync(client,catalogue,RC.ParentModel,room,null,TimeSpan.FromSeconds(75),ct);
        }
        public async Task Configure(int parent,string map){
            var device=await client.GetDeviceAsync(parent,ct);
            Require(device?.Model==RC.ParentModel&&device.Name==RC.ParentModel&&device.LocationId==RoomMap.Parse(map).Single().Location&&
                device.PropertyValues.GetValueOrDefault("cp.driverConfiguration:isConfigured").ValueKind==JsonValueKind.False,
                "Inspect the new parent before configuring it.");
            var path=Path.Combine(dir,"settings.json");
            File.WriteAllText(path,JsonSerializer.Serialize(new{steps=new[]{new{id="Settings",values=new{RoomMap=map}}}}));
            var inputs=DriverConfiguration.ReadInputs(path);
            var result=await DriverConfiguration.ConfigureAsync(client,new(parent,RC.ParentModel,
                device!.PropertyValues["cp.driverInformation:version"].ToString(),"Installed"),inputs,TimeSpan.FromSeconds(70),ct);
            Require(result.Configured,"The new parent did not finish configuration.");
            var targets=RoomMap.Parse(map).Select(x=>new RoomTarget(x.Location,x.Devices,x.Mode,x.Retained)).ToArray();
            await RC.ExpandAsync(client,parent,targets,targets,ct);
        }
        public async Task<int> Place(int parent,int room)=>
            (await RC.EnsureAsync(client,parent,room,Path.Combine(root,"children"),ct)).DeviceId;
        public async Task Verify(int parent,int room,int child,string map){
            var state=await LiveCommissioning.Read(client,parent,ct);
            Require(state.Map==map&&state.Children.Length==1&&state.Children[0].Id==child&&
                (string.IsNullOrWhiteSpace(state.Setup)||state.Setup=="[]"),"The initial room map or placement changed.");
            foreach(var d in state.Inventory.Where(d=>d.Id==parent||d.Id==child)){
                Require(d.PropertyValues.GetValueOrDefault("cp.driverConfiguration:driverLoadingStatus").ToString()=="Loaded"&&
                    new[]{"cp.driverConfiguration:isConfigured","onlineIndicator:isOnline","readyIndicator:isReady"}.All(
                        key=>d.PropertyValues.GetValueOrDefault(key).ValueKind==JsonValueKind.True),
                    "Inspect the new platform and child readiness.");
            }
        }
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task<object> InstallPlatform(Site site,PlatformRequest request,CancellationToken abort){
        Require(site.EnableCommissioning,"Commissioning is disabled.");
        var auth=ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
        Require(!string.IsNullOrWhiteSpace(auth.CertificateSha256)&&!string.IsNullOrWhiteSpace(auth.SshFingerprint),
            "Verify the processor certificate and SSH identity in DevTools.");
        string pin=CleanPin(auth.CertificateSha256!);
        Require(System.Text.RegularExpressions.Regex.IsMatch(pin,@"\A[0-9A-F]{64}\z"),"Check the saved certificate.");
        var package=Path.Combine(AppContext.BaseDirectory,"TouchpanelDirect.pkg");
        using var input=File.OpenRead(package);
        PlatformInstall.Inspect(package,input);
        string identity=site.Host+"|"+pin;
        var creds=new NetworkCredential(auth.UserName,auth.Password);
        var run=Guid.NewGuid().ToString("N");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),"TouchpanelDirect","Commissioning",pin);
        var dir=Path.Combine(root,run);
        bool apply=request.Review!=null;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(apply?420:75));var ct=deadline.Token;
        abort.ThrowIfCancellationRequested();
        using var lease=apply?await ProcessorOperationLease.AcquireAsync(site.Host,creds,auth.SshFingerprint!,run,ct):null;
        void Record(string step,object data){
            Directory.CreateDirectory(dir);
            using var f=new FileStream(Path.Combine(dir,step+".json"),FileMode.CreateNew,FileAccess.Write);
            JsonSerializer.Serialize(f,data);f.Flush(true);
        }
        try{
            await using var client=await ConfigurationClient.ConnectAsync(new ProcessorConnectionOptions{
                Host=site.Host,CertificateSha256=auth.CertificateSha256},creds,ct);
            var service=new FirstInstall(client,site,creds,auth.SshFingerprint!,package,root,dir,ct);
            if(!apply)return PlatformInstall.Plan(request,await service.Read(),identity);
            abort.ThrowIfCancellationRequested();
            return await PlatformInstall.Commission(service,request,identity,run,Record);
        }catch(Exception e)when(Directory.Exists(dir)){
            var phase=new[]{"verified","configured","parent","placement","catalogue","review"}.FirstOrDefault(s=>File.Exists(Path.Combine(dir,s+".json")));
            throw new ReviewException("Last record "+phase+". "+(e is ReviewException?e.Message:e.GetType().Name)+
                " Refresh and inspect before retrying. Record "+run);
        }finally{
            if(lease!=null){using var release=new CancellationTokenSource(20000);await lease.ReleaseAsync(release.Token);}
        }
    }
}
