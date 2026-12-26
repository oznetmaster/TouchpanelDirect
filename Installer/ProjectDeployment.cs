// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using CrestronHomeDevTools;

namespace TouchpanelDirect.Setup;

internal sealed record PanelTarget(int Parent,int Location,int Child,string IpId,string Revision);
internal sealed record ReviewedProject(int SiteId,PanelTarget Target,string Address,PanelCheck Hardware,PanelAccess Access,
    PanelArchive? Before,PanelArchive Incoming,string Folder,DateTime Expires);

internal static partial class LiveCommissioning
{
    static readonly SemaphoreSlim TransferLock=new(1,1);
    static readonly ConcurrentDictionary<string,ReviewedProject> Tickets=new();
    static readonly JsonSerializerOptions Web=new(JsonSerializerDefaults.Web);

    static string Endpoint(State current,PanelTarget target){
        Require(current.Revision==target.Revision&&current.Children.Any(d=>d.Id==target.Child&&
            d.LocationId==target.Location&&d.ManagedDeviceId=="room"+target.Location),
            "The room or panel changed. Refresh and review again.");
        using var doc=JsonDocument.Parse(current.Setup);
        var room=Items(doc.RootElement,"Rooms").Single(r=>r.GetProperty("Location").GetInt32()==target.Location);
        using var list=JsonDocument.Parse(S(room,"Panels"));
        var item=list.RootElement.EnumerateArray().Single(p=>string.Equals(S(p,"IpId"),target.IpId,StringComparison.OrdinalIgnoreCase));
        string address=S(item,"Address");
        Require(S(item,"Kind")=="Touchpanel"&&IPAddress.TryParse(address,out var ip)&&ip.ToString()==address&&
            ip.GetAddressBytes().Length==4&&ip.GetAddressBytes()[0] is >0 and <224 and not 127,
            "Select a commissioned wired panel.");
        return address;
    }

    static void CheckPanel(PanelCheck r){
        if(r.State=="ok")return;
        throw new ReviewException(r.Phase switch{
            "identity"=>"The connected hardware is not the reviewed panel model or hardware ID.",
            "connection"=>"Check SSH and SFTP access to the panel and the saved SSH port.",
            "route"=>"Check that the panel has one online IP table entry for this processor, port 49483 and the assigned IP ID.",
            "blank"=>"Cannot confirm an empty display folder. For an existing project choose the exact installed rollback VTZ.",
            "link"=>"Check the CIP port and IP table. First install requires an empty table or only the assigned processor and IP ID.",
            "commission"=>"The panel connection could not be confirmed. Check the CIP port and IP table before trying again.",
            "archive"=>"Cannot verify the saved incoming VTZ. No transfer started. Review again.",
            "changed"=>"The panel project changed during review. No transfer started. Check the panel and review again.",
            "transfer" or "readback"=>"Staging could not be verified. No load was requested. Inspect the display folder.",
            "display"=>"Check for a pending transfer or an unexpected display folder. Existing staged files are preserved.",
            _=>"Current project check failed at "+r.Phase+". Supply the exact installed VTZ as the rollback file and review again."
        });
    }

    static async Task<byte[]> Package(IFormFile file){
        Require(file.FileName.EndsWith(".vtz",StringComparison.OrdinalIgnoreCase)&&file.Length is >0 and <=PanelArchive.MaxBytes,
            "Compile the VT Pro-e project first and choose its VTZ file (up to 64 MiB).");
        using var ms=new MemoryStream((int)file.Length);await file.CopyToAsync(ms);return ms.ToArray();
    }

    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task<object> Project(Site site,int index,string? ticket,HttpContext ctx){
        Require(site.EnableCommissioning,"Choose a commissioning-enabled processor.");
        if(!await TransferLock.WaitAsync(0))throw new ReviewException("A panel check or transfer is already running.");
        try{
            foreach(var t in Tickets.Where(x=>x.Value.Expires<DateTime.UtcNow))Tickets.TryRemove(t.Key,out _);
            var auth=ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
            var pin=auth.CertificateSha256;
            Require(!string.IsNullOrWhiteSpace(pin)&&!string.IsNullOrWhiteSpace(auth.SshFingerprint),"Verify the saved DevTools pins.");
            var credentials=new NetworkCredential(auth.UserName,auth.Password);
            async Task<ConfigurationClient> Connect(CancellationToken ct)=>await ConfigurationClient.ConnectAsync(
                new ProcessorConnectionOptions{Host=site.Host,CertificateSha256=pin},credentials,ct);
            async Task<string> Resolve(PanelTarget target){
                using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await using var h=await Connect(timer.Token);
                return Endpoint(await Read(h,target.Parent,timer.Token),target);
            }
            if(ticket==null){
                var limit=ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                if(limit!=null&&!limit.IsReadOnly)limit.MaxRequestBodySize=PanelArchive.MaxBytes*2+65536;
                var form=await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                var target=JsonSerializer.Deserialize<PanelTarget>(form["target"].Single()!,Web)!;
                var file=form.Files.GetFile("project")??throw new ReviewException("Choose the compiled VTZ.");
                var input=await Package(file);var incoming=PanelArchive.Inspect(input);
                var prior=form.Files.GetFile("previous");
                var blank=form["firstInstall"]=="true";
                if(blank){
                    Require(prior==null,"First installation cannot include a previous project.");
                    Require(IPAddress.TryParse(site.Host,out var host)&&host.GetAddressBytes().Length==4&&host.ToString()==site.Host&&
                        System.Text.RegularExpressions.Regex.IsMatch(target.IpId,@"\A[0-9A-Fa-f]{2}\z"),
                        "Select a processor IPv4 address and a valid IP ID.");
                }
                var old=prior==null?input:await Package(prior);
                var before=blank?null:prior==null?incoming:PanelArchive.Inspect(old);
                Require(before==null||before.Model==incoming.Model,"The rollback package targets a different panel model.");
                var address=await Resolve(target);
                var run=Guid.NewGuid().ToString("N");
                var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
                    "TouchpanelDirect","PanelProjects",run);
                Directory.CreateDirectory(folder);
                var login=PanelAccess.Resolve(site,form["panelEntry"].ToString(),address);
                var hardware=await PanelTransfer.Run(new PanelTransport(login.Credential),PanelOperation.Review,folder,site.Host,target.IpId,before,incoming:incoming);
                CheckPanel(hardware);
                Require(!string.IsNullOrEmpty(hardware.Serial)&&!string.IsNullOrEmpty(blank?hardware.Link:hardware.Stamp),"Missing hardware identity.");
                if(!blank)await File.WriteAllBytesAsync(Path.Combine(folder,"previous.vtz"),old);
                await File.WriteAllBytesAsync(Path.Combine(folder,"incoming.vtz"),input);
                var review=new ReviewedProject(index,target,address,hardware,login.Access,before,incoming,folder,DateTime.UtcNow.AddMinutes(15));
                await File.WriteAllTextAsync(Path.Combine(folder,"review.json"),JsonSerializer.Serialize(review,Web));
                Tickets[run]=review;
                return new {ticket=run,address,incoming.Model,hardware.Firmware,hardware.Serial,project=incoming.Project,hash=incoming.Hash,
                    firstInstall=blank,hardware.Link,previous=before?.Project,previousHash=before?.Hash,files=incoming.Entries.Length,same=incoming.Hash==before?.Hash};
            }
            if(!Tickets.TryRemove(ticket,out var job)||job.SiteId!=index||job.Expires<DateTime.UtcNow)
                throw new ReviewException("Project review expired or already used. Review again.");
            using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var lease=await ProcessorOperationLease.AcquireAsync(site.Host,credentials,auth.SshFingerprint!,ticket,timer.Token);
            try{
                Require(await Resolve(job.Target)==job.Address,"Panel assignment changed.");
                var rollback=job.Before==null?null:Path.Combine(job.Folder,"previous.vtz");
                Require(rollback==null||Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(rollback)))==job.Before!.Hash,
                    "The recovery file changed. Review again.");
                ctx.RequestAborted.ThrowIfCancellationRequested();
                var loginForLoad=PanelAccess.Resolve(site,job.Access.Entry,job.Address,job.Access);
                Task<PanelCheck> Run(PanelOperation mode,PanelArchive? expected,PanelCheck previous,PanelArchive? next=null) =>
                    PanelTransfer.Run(new PanelTransport(loginForLoad.Credential),mode,job.Folder,site.Host,job.Target.IpId,expected,previous,next);
                var loaded=await Run(PanelOperation.Load,job.Before,job.Hardware,job.Incoming);
                if(loaded.State=="restarting"){
                    Require(job.Before==null&&job.Hardware.Link=="empty-41794","Unexpected restart request.");
                    var deadline=DateTime.UtcNow.AddMinutes(5);
                    await File.WriteAllTextAsync(Path.Combine(job.Folder,"restart.json"),JsonSerializer.Serialize(loaded,Web));
                    await Task.Delay(30000);
                    PanelCheck connected;
                    do{
                        await Task.Delay(5000);
                        connected=await Run(PanelOperation.Review,null,job.Hardware,job.Incoming);
                        if(connected.State=="ok"||connected.Phase!="connection")break;
                    }while(DateTime.UtcNow<deadline);
                    CheckPanel(connected);
                    Require(connected.Link=="assigned-49483"&&connected.Serial==job.Hardware.Serial,
                        "Check the panel connection after restart. No project was sent.");
                    Require(await Resolve(job.Target)==job.Address,"Panel assignment changed during restart.");
                    await File.WriteAllTextAsync(Path.Combine(job.Folder,"reconnected.json"),JsonSerializer.Serialize(connected,Web));
                    loaded=await Run(PanelOperation.Load,null,connected,job.Incoming);
                }
                if(loaded.State!="requested")CheckPanel(loaded);
                var end=DateTime.UtcNow.AddMinutes(4);
                string phase="startup";
                do{
                    await Task.Delay(5000);
                    var post=await Run(PanelOperation.Verify,job.Incoming,job.Hardware);
                    phase=post.Phase;
                    if(post.State!="ok"){
                        if(phase is "connection" or "route" or "display" or "project")continue;
                        break;
                    }
                    phase="Home session";
                    do{
                        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        await using var h=await Connect(timeout.Token);
                        var state=await Read(h,job.Target.Parent,timeout.Token);
                        Require(Endpoint(state,job.Target)==job.Address,"Assignment changed during load. Inspect the panel.");
                        var parent=state.Inventory.Single(x=>x.Id==job.Target.Parent);
                        string status=parent.PropertyValues.GetValueOrDefault("panelStatus").ToString();
                        if(status.Split('|',2)[0].Split(", ").Any(s=>s.StartsWith(
                            $"IP{job.Target.IpId} Ready R{job.Target.Location} Touchpanel",StringComparison.Ordinal))){
                            var result=new{verified=true,job.Address,stamp=post.Stamp,job.Incoming.Hash,
                                files=job.Incoming.Entries.Length,run=ticket,firstInstall=job.Before==null,rollback};
                            await File.WriteAllTextAsync(Path.Combine(job.Folder,"verified.json"),JsonSerializer.Serialize(result,Web));
                            return result;
                        }
                        await Task.Delay(2500);
                    }while(DateTime.UtcNow<end);
                }while(DateTime.UtcNow<end);
                throw new ReviewException("Load requested but not verified at "+phase+". Inspect the panel before retrying. Record "+ticket);
            }finally{using var release=new CancellationTokenSource(20000);await lease.ReleaseAsync(release.Token);}
        }finally{TransferLock.Release();}
    }
}