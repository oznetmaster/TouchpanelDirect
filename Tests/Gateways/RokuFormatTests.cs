// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using TouchpanelDirect.Runtime;

internal static class RokuFormatTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static async Task Run()
    {
        using(var window=new ArtworkWindow(600))
        {
            int calls=0;
            async Task<LiveIcon> Load(){
                Interlocked.Increment(ref calls);
                await Task.Delay(40);
                return new LiveIcon(new byte[]{1,2,3},true);
            }
            var readers=await Task.WhenAll(Enumerable.Range(0,4).Select(async _=>{
                using var icon=await window.OpenAsync("source/v1",Load,out var reused);
                Check(icon.ContentType=="image/jpeg"&&icon.ReadByte()==1,"independent cursor");
                return reused;
            }));
            Check(calls==1 && readers.Count(x=>x)==3,"one fetch for four requests");
            using(var other=await window.OpenAsync("source/v2",Load,out var hit))Check(!hit,"version changed");
            try{await window.OpenAsync("failed",()=>throw new IOException(),out _);throw new Exception("expected failure");}
            catch(IOException){}
            using(var fresh=await window.OpenAsync("failed",Load,out var hit))Check(!hit,"discard failure");
            using(var laterReader=await window.OpenAsync("source/v1",Load,out var hit))Check(hit,"late panel");
            await Task.Delay(700);
            using(var fresh=await window.OpenAsync("source/v1",Load,out var hit))Check(!hit,"expiry");
            using(var big=await window.OpenAsync("large",()=>Task.FromResult(new LiveIcon(new byte[2097153],false)),out _)){}
            using(var fresh=await window.OpenAsync("large",Load,out var hit))Check(!hit,"size cap");
            Console.WriteLine("PASS shared image work, independent readers, expiry, version, failure and memory bound");
        }
        // Separate short and extended windows. Hits never renew either expiry.
        using(var window=new ArtworkWindow(80,600))
        {
            int calls=0;
            Task<LiveIcon> LoadTile()=>Task.FromResult(new LiveIcon(new byte[]{(byte)++calls},false));
            async Task<int> Read(string key,bool retain,bool hit){
                using var tile=await window.OpenAsync(key,LoadTile,out var reused,retain);
                Check(hit==reused,"wrong cache state for "+key);
                return tile.ReadByte();
            }
            await Read("short",false,false);
            int first=await Read("roku/42/v1",true,false);
            await Task.Delay(160);
            await Read("short",false,false);
            Check(first==await Read("roku/42/v1",true,true),"lost converted pixels");
            Check(first!=await Read("roku/42/v2",true,false),"version must isolate the output");
            await Task.Delay(490);
            await Read("roku/42/v1",true,false);
            Console.WriteLine("PASS versioned Roku expiry from completion, short legacy expiry and immediate version miss");
        }
        using(var window=new ArtworkWindow(100,5000))
        {
            Task<LiveIcon> Small()=>Task.FromResult(new LiveIcon(new byte[]{7},false));
            Task<LiveIcon> Big()=>Task.FromResult(new LiveIcon(new byte[1500000],false));
            using(var first=await window.OpenAsync("first",Big,out _,true)){}
            using(var blocked=await window.OpenAsync("blocked",Big,out _,true)){}
            using(var hit=await window.OpenAsync("first",Big,out var reused,true))Check(reused,"fresh tile evicted");
            await Task.Delay(180);
            using(var replacement=await window.OpenAsync("replacement",Big,out _,true)){}
            using(var hit=await window.OpenAsync("replacement",Big,out var reused,true))Check(reused,"byte pressure");
            using(var retired=await window.OpenAsync("first",Small,out var reused,true))Check(!reused,"old bytes retained");
            for(int i=0;i<46;i++)using(await window.OpenAsync("entry"+i,Small,out _,true)){}
            await Task.Delay(180);
            using(var replacement=await window.OpenAsync("next",Small,out _)){}
            using(var hit=await window.OpenAsync("next",Small,out var reused))Check(reused,"entry pressure");
            Console.WriteLine("PASS extended Roku reuse yields entries and bytes under pressure without evicting fresh tiles");
        }
        using(var window=new ArtworkWindow(100,2500))
        {
            int loads=0;
            Task<LiveIcon> NewTile(bool jpeg){
                loads++;
                return Task.FromResult(new LiveIcon(new byte[jpeg ? 5000:12000],jpeg));
            }
            async Task All(bool hit){
                for(int k=0;k<33;k++){
                    bool jpeg=k<14;
                    using var stream=await window.OpenAsync((jpeg?"apple/art/":"roku/app/")+k,()=>NewTile(jpeg),out var shared,true);
                    Check(shared==hit && stream.Position==0 && stream.ContentType==(jpeg?"image/jpeg":"image/png"),"mixed catalogue");
                    stream.ReadByte();
                }
            }
            await All(false);
            await Task.Delay(180);
            await All(true);
            using(var updated=await window.OpenAsync("apple/revision/0",()=>NewTile(true),out var reused,true))
                Check(!reused && loads==34,"URL change");
            Console.WriteLine("PASS both catalogues retained with independent cursors and immediate Apple URL invalidation");
        }
        using var image = new Image<Rgba32>(240, 120, new Rgba32(55, 65, 101));
        using var png = new MemoryStream();
        using var jpeg = new MemoryStream();
        using var webp = new MemoryStream();
        image.SaveAsPng(png);
        image.SaveAsJpeg(jpeg);
        image.SaveAsWebp(webp);
        var data = new[] { png.ToArray(), jpeg.ToArray(), webp.ToArray() };
        string[] types = { "image/png", "IMAGE/JPEG; charset=binary", "image/webp" };
        string[] ids = { "11", "22", "33" };
        for (int j = 0; j < data.Length; j++)
        {
            using var buf = RokuArtwork.Prepare(data[j], types[j], out bool convertedTile, true);
            using var tile = Image.Load<Rgba32>(buf);
            Check(convertedTile && tile.Width == 133 && tile.Height == 100 && tile[0,0].A == 255 &&
                tile[60,50].B > 90 && tile[60,1].B < 50, "Preserve wide artwork with padding");
        }
        using (var input = new Image<Rgba32>(100, 100, new Rgba32(0,120,80,128)))
        using (var original = new MemoryStream())
        {
            input.SaveAsPng(original);
            using var bytes = RokuArtwork.Prepare(original.ToArray(), "image/png", out _, true);
            using var square = Image.Load<Rgba32>(bytes);
            Check(square.Width == 100 && square.Height == 100 && square[50,50].A == 255, "Opaque square");
        }
        Console.WriteLine("PASS shared aspect fit, letterbox and opaque pixels");
        foreach(var (w,h) in new[]{(100,100),(133,100),(99,100),(134,100),(100,99),(512,512)})
        {
            using var source=new Image<Rgba32>(w,h,new Rgba32(22,66,155));
            using var encoded=new MemoryStream();
            source.SaveAsJpeg(encoded);
            var raw=encoded.ToArray();
            using var result=RokuArtwork.Prepare(raw,"image/jpeg",out bool converted,true);
            bool original=h==100 && w>=100 && w<=133;
            Check(converted!=original && (original ? result.ContentType=="image/jpeg" && result.ToArray().SequenceEqual(raw)
                                                   : result.ContentType=="image/png"),"fitted JPEG geometry guard");
            if(original){
                raw[raw.Length-1]=0;
                bool rejected=false;
                try{using var broken=RokuArtwork.Prepare(raw,"image/jpeg",out _,true);}
                catch(InvalidDataException){rejected=true;}
                Check(rejected,"bad JPEG terminator");
            }
        }
        Console.WriteLine("PASS strict JPEG passthrough, aspect fallback, MIME, identity and invalid terminator");
        foreach(ushort orient in new ushort[]{0,1,2,3,4,5,6,7,8})
        {
            using var source=new Image<Rgba32>(100,100,new Rgba32(50,90,130));
            var profileTest=source.Metadata.ExifProfile=new ExifProfile();
            profileTest.SetValue(ExifTag.Software,"Fixture");
            if(orient!=0)profileTest.SetValue(ExifTag.Orientation,orient);
            using var enc=new MemoryStream();
            source.SaveAsJpeg(enc);
            var raw=enc.ToArray();
            using var tile=RokuArtwork.Prepare(raw,"image/jpeg",out bool converted,true);
            Check(converted==(orient>1) && (orient>1?tile.ContentType=="image/png":tile.ToArray().SequenceEqual(raw)),"orientation fallback");
        }
        Console.WriteLine("PASS JPEG EXIF no orientation, normal, mirrored and rotated");
        foreach(var (w,h) in new[]{(290,218),(540,405),(542,406),(280,210),(1024,1024),(101,101),(240,120),(120,240),(32,32)})
        foreach(bool alpha in new[]{false,true})
        {
            using var source=new Image<Rgba32>(w,h);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
                source[x,y]=new Rgba32((byte)(x%9*31),(byte)(y%4*85),(byte)((x/3+y/6)%2*255),
                    (byte)(alpha?(x/5+y/7)%4*85:255));
            using var encoded=new MemoryStream();
            source.SaveAsWebp(encoded);
            var raw=encoded.ToArray();
            // Match the source pixels exactly for this resampler regression test.
            using var decoded=Image.Load<Rgba32>(raw);
            using var other=decoded.Clone();
            using var reference=RokuArtwork.FitTile(decoded);
            using var fast=RokuArtwork.FitTile(other,true);
            using var orig=Image.Load<Rgba32>(reference);
            using var trial=Image.Load<Rgba32>(fast,out var codec);
            Check(trial.Size()==orig.Size() && codec.DefaultMimeType=="image/png","geometry and type");
            int peak=0;double sum=0;
            for(int y=0;y<trial.Height;y++)for(int x=0;x<trial.Width;x++)
            {
                var a=orig[x,y];var b=trial[x,y];
                Check(b.A==255,"opaque");
                int r=Math.Abs(a.R-b.R),g=Math.Abs(a.G-b.G),d=Math.Abs(a.B-b.B);
                peak=Math.Max(peak,Math.Max(r,Math.Max(g,d)));sum+=r+g+d;
            }
            double mae=sum/(trial.Width*trial.Height*3);
            Console.WriteLine($"Resample {w}x{h} alpha={alpha} mean={mae:F3} peak={peak}");
            Check(mae<1 && peak<=4,"reduction accuracy");
        }
        Console.WriteLine("PASS fixed-point triangle matching, opaque and alpha patterns, bounds and fallback");
        int reads = 0;
        string firstVersion = "1";
        var profile = JsonSerializer.Serialize(new {
            Version = 1, Name = "Test", MainJoin = 215,
            Bindings = new[] { new { Input = "D1", Press = "Right" } },
            Grids = new[] { new { Slot = 1, Player = "roku:13", PageSize = 3, Press = 120,
                Visible = 130, Label = 140, Graphic = 160, Next = "K14", Prev = "K13" } }
        });
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, profile);
        var spec = new { Kind = "TSR-302", Address = "192.0.2.2", IpId = "38", RfId = "05", Room = 101, ProfileJson = profile };
        var panels = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] {spec}));
        var grid = panels.Single().Map.Grids.Single();
        var catalog = Tuple.Create(ids, ids, (Func<string,bool>)(_ => true));
        grid.ReadCatalog = () => catalog;
        grid.RokuHost = "192.0.2.3";
        var artwork = new RokuArtwork(grid, "127.0.0.1", path =>
        {
            if (path == "apps") return Tuple.Create(Encoding.UTF8.GetBytes("<apps>" +
                string.Concat(ids.Select(x => $"<app id='{x}' version='{(x == ids[0] ? firstVersion : "1")}'/>")) + "</apps>"), "text/xml");
            int i = Array.IndexOf(ids, path.Substring("icon/".Length));
            Interlocked.Increment(ref reads);
            return Tuple.Create(data[i], types[i]);
        });
        using var server = new ProjectHost(panels, _ => {}, IPAddress.Loopback, 0, _ => spec.Address, true);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        Check(SpinWait.SpinUntil(() => grid.ResolveIcon("11").Length > 0, 4000), "app mapping");
        string Url(int i) => $"http://127.0.0.1:{server.BoundPort}" + new Uri(grid.ResolveIcon(ids[i])).AbsolutePath;
        string AfterRestart(string version)
        {
            var other = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] {spec})).Single().Map.Grids.Single();
            other.ReadCatalog = () => catalog;
            other.RokuHost = grid.RokuHost;
            _ = new RokuArtwork(other, "127.0.0.1", path => Tuple.Create(Encoding.UTF8.GetBytes(
                $"<apps><app id='42' version='1'/><app id='11' version='{version}'/></apps>"), "text/xml"));
            Check(SpinWait.SpinUntil(() => other.ResolveIcon("11").Length > 0, 4000), "restart catalogue");
            return other.ResolveIcon("11");
        }
        Check(AfterRestart("1") == grid.ResolveIcon("11"), "stable URL across restart and layout change");
        Check(AfterRestart("2") != grid.ResolveIcon("11"), "new URL for updated application");
        Check(reads == 0, "no speculative downloads");
        async Task Get(int i)
        {
            using var res = await client.GetAsync(Url(i));
            res.EnsureSuccessStatusCode();
            var policy = res.Headers.CacheControl;
            Check(policy != null && policy.Public && !policy.Private && !policy.NoCache && !policy.NoStore &&
                policy.MaxAge == TimeSpan.FromDays(365) && policy.Extensions.Any(x => x.Name == "immutable") &&
                res.Headers.Date.HasValue && res.Content.Headers.Expires - res.Headers.Date == TimeSpan.FromDays(365),
                "live versioned artwork cache lifetime");
            var body = await res.Content.ReadAsByteArrayAsync();
            Check(res.Content.Headers.ContentType.MediaType == (i == 1 ? "image/jpeg" : "image/png"), "MIME");
            Check(body.Length == res.Content.Headers.ContentLength && res.Headers.CacheControl.Public, "headers");
            if (i < 2) Check(body.SequenceEqual(data[i]), "unchanged native bytes");
            else
            {
                using var converted = Image.Load(body, out var format);
                Check(format.DefaultMimeType == "image/png" && converted.Width == 152 && converted.Height == 76, "WebP conversion");
            }
            Check(SpinWait.SpinUntil(() => grid.RokuPrepared(grid.ResolveIcon(ids[i])), 1000), "slot ready after HTTP write");
        }
        for (int pass = 0; pass < 2; pass++) await Task.WhenAll(Get(0), Get(1), Get(2));
        Check(reads == 6 && artwork.Summary.Contains("2 converted 2 PNG 2 JPEG 0 failed"), "on demand only");
        int dirty = 0;
        var history = grid.History = new GridTrace("RF05", 3, 2, () => Interlocked.Increment(ref dirty));
        history.Page(2);
        using (var trace = (LiveIcon)await grid.LiveImage(new Uri(grid.ResolveIcon(ids[0])).AbsolutePath))
        {
            history.Page(1);
            trace.Written();
        }
        using (await grid.LiveImage(new Uri(grid.ResolveIcon(ids[2])).AbsolutePath)) {}
        string report = history.Snapshot();
        Check(report.Contains("p2 req#1 tile=1.1") && report.Contains("p1 wrote#1") &&
            report.Contains("p1 req#2 tile=2.1") && report.Contains("p1 aborted#2") &&
            !report.Contains("http") && dirty == 6, "request page, owner, delayed write and aborted response");
        history.Address(2120, grid.ResolveIcon(ids[0]));
        var tag = new Uri(grid.ResolveIcon(ids[0])).AbsolutePath.Substring(6,8);
        Check(history.Snapshot().Contains("url2120 @" + tag) && report.Contains("tile=1.1 @" + tag),
            "anonymised same path on the send and the request");
        for (int i = 0; i < 70; i++) history.Send("url", i);
        Check(history.Snapshot().Split("; ").Length == 64 && !history.Snapshot().Contains("req#"), "bounded timeline");
        grid.History = null;
        await Get(2);
        Check(dirty == 77, "disabled history stays quiet");
        string retained = grid.ResolveIcon(ids[0]);
        grid.LeaveRokuPage();
        Check(grid.RokuPrepared(retained) && !grid.RokuRequested(retained), "keep completed paths, forget previous requests");
        grid.LeaveRokuPage();
        Check(ids.All(id => grid.RokuPrepared(grid.ResolveIcon(id))) && reads == 9, "Power twice still retains all confirmed paths");
        using (var old = (LiveIcon)await grid.LiveImage(new Uri(retained).AbsolutePath))
        {
            Check(grid.RokuRequested(retained) && !grid.RokuPrepared(retained), "conversion is not delivery");
            grid.LeaveRokuPage();
            old.Written();
            Check(!grid.RokuPrepared(retained) && !grid.RokuRequested(retained), "late prior response cannot reveal a new page");
            Check(grid.RokuPrepared(grid.ResolveIcon(ids[1])), "one missing response cannot disturb another tile");
        }
        Check(retained == grid.ResolveIcon(ids[0]), "stable panel URL across visits");
        await Get(0);
        using var late = (LiveIcon)await grid.LiveImage(new Uri(retained).AbsolutePath);
        types[0] = "image/jpeg";
        using var mismatch = await client.GetAsync(Url(0));
        Check(mismatch.StatusCode == HttpStatusCode.NotFound && mismatch.Headers.CacheControl.NoStore, "MIME mismatch");
        late.Written();
        Check(!grid.RokuPrepared(retained) && grid.ResolveIcon(ids[0]) == retained, "failed response discards old completion, keeps URL");
        types[0] = "image/png";
        await Get(0);
        void RefreshCatalog(string[] members)
        {
            var before = grid.IconRevision();
            catalog = Tuple.Create(members, members, (Func<string,bool>)(_ => true));
            grid.ResolveIcon(ids[0]);
            Check(SpinWait.SpinUntil(() => grid.IconRevision() != before, 4000), "catalogue refresh");
        }
        grid.LeaveRokuPage();
        RefreshCatalog(ids.Reverse().ToArray());
        Check(grid.RokuPrepared(retained), "reordering preserves completed versioned paths");
        firstVersion = "2";
        RefreshCatalog(new[] { ids[0], ids[1] });
        Check(!grid.RokuPrepared(retained) && grid.ResolveIcon(ids[0]) != retained &&
            !grid.RokuPrepared(grid.ResolveIcon(ids[0])), "changed version must fetch again");
        Check(grid.RokuPrepared(grid.ResolveIcon(ids[1])), "retain unchanged neighbour");
        RefreshCatalog(ids);
        Check(!grid.RokuPrepared(grid.ResolveIcon(ids[2])), "removed app cannot inherit its old completion");
        using (var first = await client.GetAsync(Url(0)))
        {
            var entityTag = first.Headers.ETag.ToString();
            using var check = new HttpRequestMessage(HttpMethod.Get, Url(0));
            check.Headers.TryAddWithoutValidation("If-None-Match", "\"unrelated\", W/" + entityTag);
            using var reply = await client.SendAsync(check);
            Check(reply.StatusCode == HttpStatusCode.NotModified && reply.Headers.ETag.ToString() == entityTag &&
                (await reply.Content.ReadAsByteArrayAsync()).Length == 0 && reply.Headers.CacheControl.Public &&
                SpinWait.SpinUntil(() => grid.RokuPrepared(grid.ResolveIcon(ids[0])),1000), "conditional reuse");
            using var stale = new HttpRequestMessage(HttpMethod.Get, Url(0));
            stale.Headers.TryAddWithoutValidation("If-None-Match", "\"stale\"");
            using var full = await client.SendAsync(stale);
            Check(full.StatusCode == HttpStatusCode.OK && (await full.Content.ReadAsByteArrayAsync()).SequenceEqual(data[0]), "stale entityTag full response");
        }
        var sample = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] {spec}));
        var ag = sample.Single().Map.Grids.Single();
        ag.ReadCatalog = () => catalog;
        string cdn = "https://is1-ssl.mzstatic.com/image/a.png";
        int pulls = 0;
        _ = new RokuArtwork(ag, "127.0.0.1", resource => {
            Check(resource == cdn, "known CDN destination only");
            Interlocked.Increment(ref pulls);
            return Tuple.Create(data[0], "image/png");
        }, panel:"lab", appleLookup:id => id == ids[0] ? cdn : "", appleVersion:() => 1);
        using (var relay = new ProjectHost(sample, _ => {}, IPAddress.Loopback, 0, _ => spec.Address, true))
        {
            string u = ag.ResolveIcon(ids[0]);
            string path = new Uri(u).AbsolutePath;
            string local = $"http://127.0.0.1:{relay.BoundPort}" + path;
            Check(path.Length == 34 && path.StartsWith("/appl-") && ag.ResolveIcon(ids[1]) == "" &&
                ag.ResolveIcon(ids[0]) == u && pulls == 0, "stable local URL without prefetch");
            for (int i=1; i<=2; i++)
            {
                using var response = await client.GetAsync(local);
                Check((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(data[0]) && pulls == i &&
                    response.Headers.ETag != null && response.Headers.CacheControl.Public &&
                    SpinWait.SpinUntil(() => ag.RokuPrepared(u),1000), "relay on demand and completion");
            }
            cdn = cdn.Replace("a.png","b.png");
            Check(ag.ResolveIcon(ids[0]) != u && !ag.RokuPrepared(u), "changed artwork");
            using var retired = await client.GetAsync(local);
            Check(retired.StatusCode == HttpStatusCode.NotFound && pulls == 2, "retired path cannot fetch");
            Console.WriteLine("PASS Apple relay shares panel HTTP handling without retaining image bytes");
        }
        // Exercise actual independent TCP connections. Neither gate opens until
        // both the clear PNG and a previously completed image have been served.
        using (var cache = new ArtworkWindow())
        {
            var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int cold=0, ready=0;
            _ = new RokuArtwork(ag,"127.0.0.1", panel:"async", appleLookup:id=>"https://example.invalid/"+id,
                appleVersion:()=>1,window:cache,fetchAsync:async address=>{
                    if(address=="https://example.invalid/"+ids[0]) Interlocked.Increment(ref ready);
                    else {
                        if(Interlocked.Increment(ref cold)==2)entered.TrySetResult(true);
                        await hold.Task;
                    }
                    return Tuple.Create(data[0],"image/png");
                });
            using var asyncHost = new ProjectHost(sample,_=>{},IPAddress.Loopback,0,_=>spec.Address,true);
            string origin=$"http://127.0.0.1:{asyncHost.BoundPort}";
            string uri(int i)=>origin+new Uri(ag.ResolveIcon(ids[i])).AbsolutePath;
            async Task Quick(){
                var clear=client.GetByteArrayAsync(origin+ProjectHost.BlankPath);
                var cached=client.GetByteArrayAsync(uri(0));
                await Task.WhenAll(clear,cached).WaitAsync(TimeSpan.FromSeconds(2));
                Check((await clear).Length==69 && (await cached).SequenceEqual(data[0]) && ready==1,"ready response");
            }
            await client.GetByteArrayAsync(uri(0));
            var blocked=new[]{client.GetByteArrayAsync(uri(1)),client.GetByteArrayAsync(uri(2)),client.GetByteArrayAsync(uri(1))};
            try{
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await Quick();
                Check(blocked.All(x=>!x.IsCompleted)&&cold==2,"blocked download independence");
            }finally{hold.TrySetResult(true);}
            Check((await Task.WhenAll(blocked)).All(x=>x.SequenceEqual(data[0]))&&cold==2,"coalesced download results");
            Console.WriteLine("PASS clear and cached responses bypass two stalled downloads, duplicate fetch shared");
            using var cpuHold=new ManualResetEventSlim();
            var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job=RokuArtwork.ConvertAsync(()=>{
                started.SetResult(true);
                if(!cpuHold.Wait(5000))throw new TimeoutException();
                return new LiveIcon(data[0],false);
            });
            try{
                await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await Quick();
                Check(!job.IsCompleted,"converter remained busy");
            }finally{cpuHold.Set();}
            (await job).Dispose();
            Console.WriteLine("PASS clear and cached responses bypass a stalled single converter");
        }
        // A 12+8+9 simultaneous panel burst must not shed clients.
        int beforeBurst = reads;
        var burst = await Task.WhenAll(Enumerable.Range(0,29).Select(_ => client.GetByteArrayAsync(Url(0))));
        Check(reads == beforeBurst + 29 && burst.All(b => b.SequenceEqual(data[0])), "queued panel burst");
        types[1] = "image/jpeg";
        data[1] = data[1][..^2];
        using var truncated = await client.GetAsync(Url(1));
        Check(truncated.StatusCode == HttpStatusCode.NotFound, "truncated JPEG");
        Console.WriteLine("PASS Roku HTTP native PNG/JPEG, WebP conversion, concurrent MIME, no cache, failures");
    }
}
