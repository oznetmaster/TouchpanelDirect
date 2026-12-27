// Copyright (c) 2026 Neil Colvin. See LICENSE.
using TouchpanelDirect.Setup;
using CrestronHomeDevTools;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

// Keep the commissioning surface checked at compile time without issuing any Home commands.
if (args.Contains("--verify-devtools"))
{
    Console.WriteLine(typeof(ConfigurationClient).Assembly.GetName().FullName);
    Console.WriteLine(string.Join(", ", new[] {
        nameof(ConfigurationClient.GetManagedChildrenAsync),
        nameof(ManagedDeviceCommissioning.CommissionAsync),
        nameof(DriverConfiguration.BeginManagedDeviceAsync),
        nameof(ManagedDeviceCommissioning.RemoveCreatedAsync),
        nameof(DriverDeployment.DeployAsync),
        nameof(ConfigurationClient.PlanDriverUpdateAsync),
        nameof(HomeApiClient.GetMediaRoomsAsync)
    }));
    return;
}
var argsFile = args.FirstOrDefault(a=>a.EndsWith(".json",StringComparison.OrdinalIgnoreCase));
const string LIST_NAME = "Processors.json";
var listFile = argsFile == null ? ProcessorList.DefaultFile(args.Contains("--test")) : Path.GetFullPath(argsFile);
var canRegister = Path.GetFileName(listFile).Equals(LIST_NAME, StringComparison.OrdinalIgnoreCase);
Site[] sites = argsFile == null && !File.Exists(listFile) ? [] :
    JsonSerializer.Deserialize<Site[]>(File.ReadAllText(listFile)) ?? throw new InvalidDataException();
if (args.Length != 0 && args[0] == "--assets")
{
    if (args.Length is not (4 or 5) || args[1] != argsFile ||
        (args.Length == 5 && args[4] != "--apply"))
        throw new ReviewException("Use --assets sites.json host folder [--apply].");
    var selected = sites.Single(s => s.Host == args[2]);
    var files = SiteAssets.Inspect(args[3]);
    foreach (var asset in files)
        Console.WriteLine($"{asset.Name} {asset.Data.Length} {asset.Digest}");
    if (args.Length == 5)
    {
        if (!ProcessorList.Available) throw new PlatformNotSupportedException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        int added = await SiteAssets.Stage(selected, files, deadline.Token);
        Console.WriteLine($"Verified {files.Length} files on {selected.Host}, added {added}.");
    }
    return;
}
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback,0));
var app=builder.Build();
#if DEVTOOLS_KEYCHAIN
if (ProcessorList.Session is { } session)
    app.Lifetime.ApplicationStopped.Register(session.Dispose);
#endif
var nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var page=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Setup.html"));
var url="";
app.Use(async (ctx,next)=>{
    var req=ctx.Request;
    ctx.Response.Headers.CacheControl="no-store";
    ctx.Response.Headers["X-Frame-Options"]="DENY";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    if("http://"+req.Host!=url || (req.Path!="/" &&
        (req.Headers["X-Setup"]!=nonce || req.Headers["Origin"]!=url || req.Method!="POST"))){
        ctx.Response.StatusCode=403;return;
    }
    await next();
});
app.MapGet("/",()=>Results.Text(page,"text/html; charset=utf-8"));
var registration = new SemaphoreSlim(1, 1);
object PublicSites() => sites.Select((s,i) => new { index = i, s.Name, s.Host, s.EnableCommissioning }).ToArray();
app.MapPost("/sites", () => PublicSites());
app.MapPost("/registration", () => new
{
    supported = ProcessorList.Available,
    canRegister,
    mac = OperatingSystem.IsMacOS()
});
app.MapPost("/sites/add", async Task<IResult> (Site input) =>
{
    if (!canRegister)
        return Results.StatusCode(403);
    try
    {
        // Append only. Existing open tabs and project tickets retain their indexes.
        await registration.WaitAsync();
        try
        {
            sites = ProcessorList.Add(listFile, sites, input);
            return Results.Json(PublicSites());
        }
        finally { registration.Release(); }
    }
    catch (ReviewException ex) { return Results.Problem(ex.Message, statusCode: 409); }
    catch (Exception)
    {
        return Results.Problem("Check the local processor list, file permissions and paths. Close other installer sessions and try again.", statusCode: 409);
    }
});
static bool IsUnreachable(Exception error)
{
    for (Exception? cause = error; cause != null; cause = cause.InnerException)
    {
        if (cause is System.Net.Sockets.SocketException socket &&
            socket.SocketErrorCode is System.Net.Sockets.SocketError.HostUnreachable
                or System.Net.Sockets.SocketError.NetworkUnreachable)
            return true;
    }
    return false;
}

app.MapPost("/read/{index:int}",async (int index,HttpContext ctx)=>{
    if(index<0 || index>=sites.Length || !ProcessorList.Available)return Results.BadRequest();
    try {
        var site=sites[index];
        var auth=ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
        if(string.IsNullOrWhiteSpace(auth.CertificateSha256))return Results.Problem("No saved processor certificate. Verify it in DevTools.");
        using var time=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        time.CancelAfter(TimeSpan.FromSeconds(65));
        var ct=time.Token;
        await using var home=await ConfigurationClient.ConnectAsync(
            new ProcessorConnectionOptions{Host=site.Host,CertificateSha256=auth.CertificateSha256},
            new NetworkCredential(auth.UserName,auth.Password),ct);
        var rooms=(await home.GetLocationsAsync(ct)).Where(x=>x.Category=="Room").ToArray();
        var devices=await home.GetDevicesAsync(ct);
        var drivers=new List<object>();
        var fields = new HashSet<string> { "RoomMap", "PanelSetup", "EnableDiagnostics" };
        foreach (var entry in devices.Where(d => d.Model == RoomCommissioning.ParentModel))
        {
            var d=await home.GetDeviceAsync(entry.Id,ct)??throw new InvalidDataException();
            if(d.Model!=entry.Model || d.Id!=entry.Id)throw new InvalidDataException();
            var v=d.PropertyValues;
            var values=new Dictionary<string,string>();
            foreach(var item in v["cp.driverConfiguration:configurationItems"].EnumerateArray()){
                var key=item.GetProperty("Id").GetString()!;
                if(!fields.Contains(key))continue;
                var val=item.GetProperty("Value");
                values.Add(key,val.TryGetProperty("CurrentValue",out var cur)?cur.ToString():"");
            }
            object? platform=null;
            bool mapped=values.Remove("RoomMap",out var map);
            values.Remove("PanelSetup",out var setup);
            bool diagnostics = values.Remove("EnableDiagnostics", out var setting) &&
                bool.TryParse(setting, out var enabled) && enabled;
            if(mapped){
                var children = devices.Where(x => x.ParentDeviceId == d.Id).ToArray();
                if (diagnostics)
                {
                    foreach (var child in children.Where(c => c.Model == RoomCommissioning.ChildModel &&
                        !c.PropertyValues.ContainsKey("inputHistory")))
                    {
                        var detail = await home.GetDeviceAsync(child.Id, ct);
                        if (detail?.Id == child.Id && detail.ParentDeviceId == d.Id &&
                            detail.PropertyValues.TryGetValue("inputHistory", out var text))
                            child.PropertyValues["inputHistory"] = text;
                    }
                }
                platform=PlatformReader.Snapshot(map!,setup??"",v.TryGetValue("panelStatus",out var status)?status.ToString():"",
                    children,rooms.ToDictionary(r=>r.Id,r=>r.Name), diagnostics);
            }
            var version = v["cp.driverInformation:version"].ToString();
            drivers.Add(new
            {
                d.Id, d.Name, d.Model, version, values, platform,
                commissioningVersion = RoomCommissioning.Version,
                compatible = mapped && PlatformInstall.Build(version)
            });
        }
        return Results.Json(new{drivers,archives=site.EnableCommissioning ? LiveCommissioning.Archives(site.Host,auth.CertificateSha256) : Array.Empty<object>(),rooms=rooms.Select(r=>new{r.Id,r.Name,devices=devices
            .Where(d=>d.LocationId==r.Id && !string.IsNullOrWhiteSpace(d.Name))
            .Select(d=>new{d.Id,d.Name,d.Model})})});
    } catch (Exception ex) when (OperatingSystem.IsMacOS() && IsUnreachable(ex)) {
        return Results.Json(new { code = "networkUnreachable" }, statusCode: 503);
    } catch(Exception ex) {
        return Results.Problem("Cannot read the processor. Check the saved DevTools connection and network. ("+ex.GetType().Name+")");
    }
});
app.MapPost("/assets/{index:int}", async Task<IResult> (int index, HttpContext ctx) =>
{
    if (index < 0 || index >= sites.Length || !ProcessorList.Available || !sites[index].EnableCommissioning)
        return Results.StatusCode(403);
    if (!ctx.Request.HasFormContentType || ctx.Request.ContentLength is null or > 103809024)
        return Results.BadRequest();
    var limit = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false })
        limit.MaxRequestBodySize = 103809024;
    try
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var form = await ctx.Request.ReadFormAsync(timeout.Token);
        if (form.Files.Count is < 1 or > 1024 || form.Files.Any(f => f.Name != "asset" || f.Length > 67108864))
            throw new ReviewException("Select Go project pairs or app PNGs within the upload limits.");
        var files = SiteAssets.Validate(form.Files.Select(f =>
        {
            using var stream = f.OpenReadStream();
            var bytes = new byte[checked((int)f.Length)];
            stream.ReadExactly(bytes);
            return new SiteAssets.Asset(f.FileName, bytes);
        }));
        int added = await SiteAssets.Stage(sites[index], files, timeout.Token);
        return Results.Json(new { added, verified = files.Length });
    }
    catch (ReviewException e) { return Results.Problem(e.Message, statusCode:409); }
    catch (Exception) { return Results.Problem("Check the files, available storage and processor connection. Existing assets are preserved.", statusCode:409); }
});
app.MapPost("/migration/{index:int}", async Task<IResult> (int index, MigrationRequest request, HttpContext ctx) =>
{
    if (index < 0 || index >= sites.Length || !sites[index].EnableCommissioning || !ProcessorList.Available)
        return Results.StatusCode(403);
    try
    {
        return Results.Json(await LiveCommissioning.Migrate(sites[index], request, ctx.RequestAborted));
    }
    catch (ReviewException error)
    {
        return Results.Problem(error.Message, statusCode: 409);
    }
    catch (Exception error)
    {
        return Results.Problem("Review Home and the local migration record before retrying. (" + error.GetType().Name + ")");
    }
});
app.MapPost("/platform/{index:int}",async Task<IResult> (int index,PlatformRequest request,HttpContext ctx)=>{
    if(index<0||index>=sites.Length||!sites[index].EnableCommissioning||!ProcessorList.Available)
        return Results.StatusCode(403);
    try{return Results.Json(await LiveCommissioning.InstallPlatform(sites[index],request,ctx.RequestAborted));}
    catch(ReviewException e){return Results.Problem(e.Message,statusCode:409);}
    catch(Exception e){return Results.Problem("Check the bundled platform package and saved DevTools connection. Refresh before retrying. ("+e.GetType().Name+")");}
});
app.MapPost("/apply/{index:int}", async Task<IResult> (int index,Change change,HttpContext ctx)=>{
    if(index<0||index>=sites.Length||!ProcessorList.Available||!sites[index].EnableCommissioning)
        return Results.StatusCode(403);
    try{
        ctx.RequestAborted.ThrowIfCancellationRequested();
        return Results.Json(await LiveCommissioning.Apply(sites[index],change));
    }catch(ReviewException e){return Results.Problem(e.Message,statusCode:409);}
    catch(Exception e){return Results.Problem("Check the processor lease and connection. Refresh before retrying. ("+e.GetType().Name+")");}
});
app.MapPost("/project/{index:int}/{ticket?}", async Task<IResult> (int index,string? ticket,HttpContext ctx)=>{
    if(index<0||index>=sites.Length||!ProcessorList.Available||!sites[index].EnableCommissioning)
        return Results.StatusCode(403);
    try{
        return Results.Json(await LiveCommissioning.Project(sites[index],index,ticket,ctx));
    }catch(ReviewException e){return Results.Problem(e.Message,statusCode:409);}
    catch(Exception e){return Results.Problem("Cannot verify the panel operation ("+e.GetType().Name+"). "+
        (ticket==null?"Check the VTZ and connection.":"Check the panel before retrying. Record "+ticket));}
});
if (OperatingSystem.IsMacOS())
{
    // Finder launches the bundle without a console. Let the user end the loopback server.
    app.MapPost("/quit", (HttpContext context) =>
    {
        context.Response.OnCompleted(() =>
        {
            app.Lifetime.StopApplication();
            return Task.CompletedTask;
        });
        return Results.Json(new { closed = true });
    });
}
await app.StartAsync();
url=app.Urls.Single();
var link=url+"/#"+nonce;
if(args.Contains("--test"))File.WriteAllText("local-test.url.txt",link);
else {
    Console.WriteLine("Touchpanel Direct is running. Keep this window open while editing. Press Ctrl+C to close.");
    Process.Start(new ProcessStartInfo(link){UseShellExecute=true});
}
await app.WaitForShutdownAsync();
#if DEVTOOLS_KEYCHAIN
if (args.Contains("--test") && ProcessorList.Session is { } metrics)
{
    Console.WriteLine($"Session processor={metrics.ProcessorReads} panel={metrics.PanelReads} hits={metrics.Hits} remaining={metrics.Count}");
}
#endif

