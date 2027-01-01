// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using TouchpanelDirect.Runtime;

internal static class IconGridTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new Exception(message);
    }

    private static async Task CheckSymbols()
    {
        var grid = new TileGrid { Player = "apple:12", AppleStores = "au,gb,us", Icons = Array.Empty<string>() };
        const string host = "192.0.2.1";
        if (grid.IconFor(host, "com.apple.unknown") != "") throw new Exception("Unknown system app");
        grid.ResolveIcon = id => "https://example.org/test.jpg";
        Check(grid.IconFor(host, "com.broadwayhd.appletv") == grid.ResolveIcon("com.broadwayhd.appletv"), "Store artwork unchanged");
        grid.Art = [new TileGrid.Artwork { Id = "com.apple.TVSettings", Icon = "123456789abc" }];
        Check(grid.IconFor(host, "com.apple.TVSettings").EndsWith("/123456789abc.png"), "Site override");
        grid.Art = null;
        var profile = JsonSerializer.Serialize(new {
            Version=1, Name="Apple", MainJoin=215, Bindings=new[] {new { Input="D1", Press="Right" }},
            Grids=new[] {new {Slot=1,Player="apple:12",AppleStores="us",Label=20,Graphic=50,Visible=80,Press=110,Next="D2",Prev="D3"}}
        });
        var site = new Installation(host, 101, "Room", "Player", 0, null, null, profile);
        var panels = PanelSpec.LoadPlatform(site,JsonSerializer.Serialize(new[] {
            new { Kind="Go", Address="192.0.2.2", IpId="40", Room=101, Project="Apps", ProfileJson=profile }}));
        using var server = new ProjectHost(panels,_=>{},IPAddress.Loopback,0,_=>"",true);
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:"+server.BoundPort) };
        using (var clear = await http.GetAsync(ProjectHost.BlankPath))
        {
            var cache = clear.Headers.CacheControl;
            Check(clear.IsSuccessStatusCode && clear.Headers.ETag != null && cache.Public &&
                cache.MaxAge == TimeSpan.FromDays(365) && cache.Extensions.Any(v=>v.Name=="immutable"),"Transparent PNG freshness");
            using var pixels = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(await clear.Content.ReadAsByteArrayAsync());
            Check(pixels.Width==4 && pixels.Height==4 && Enumerable.Range(0,16).All(i=>pixels[i%4,i/4].A==0),"Transparent PNG pixels");
            using var validate = new HttpRequestMessage(HttpMethod.Get,ProjectHost.BlankPath);
            validate.Headers.IfNoneMatch.Add(clear.Headers.ETag);
            using var cached = await http.SendAsync(validate);
            Check(cached.StatusCode==HttpStatusCode.NotModified && (await cached.Content.ReadAsByteArrayAsync()).Length==0,
                "Transparent PNG revalidation");
            Check(System.Threading.SpinWait.SpinUntil(()=>server.LiveStatus.Contains("Clear PNG GET 2 sent 1 unchanged 1"),1000),
                "Separate clear requests from image bodies");
        }
        var paths = new System.Collections.Generic.HashSet<string>();
        foreach (string suffix in "TVAppStore Arcade facetime Fitness TVHomeSharing TVMovies TVMusic TVPhotos podcasts TVSearch TVSettings Sing TVWatchList TVShows TVTrailers".Split(' '))
        {
            string id = "com.apple." + suffix;
            string path = AppleSymbols.PathFor(id);
            Check(paths.Add(path) && grid.IconFor(host,id)=="http://"+host+":49482"+path,"Path match "+id);
            using var response = await http.GetAsync(path);
            var body = await response.Content.ReadAsByteArrayAsync();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)).ToLowerInvariant();
            Check(response.IsSuccessStatusCode && path.Contains(hash[..20]) && response.Content.Headers.ContentType.MediaType=="image/png" &&
                  response.Headers.CacheControl.Public && response.Headers.ETag!=null, "Versioned PNG "+id);
            using var decoded = SixLabors.ImageSharp.Image.Load(body);
            Check(decoded.Width==100 && decoded.Height==100,"Dimensions");
        }
        using var missing = await http.GetAsync("/tv-00000000000000000000.png");
        Check(missing.StatusCode==HttpStatusCode.NotFound && missing.Headers.CacheControl.NoStore,"Reject unknown symbol");
        Console.WriteLine("PASS built-in Apple app symbols, hashed URLs, HTTP, dimensions, overrides and fallback");
    }

    internal static async Task Run()
    {
        await CheckSymbols();
        var keys = Enumerable.Range(1, 20).Select(i => i.ToString("x12")).ToArray();
        var profile = JsonSerializer.Serialize(new
        {
            Version = 1, Name = "Tiles", MainJoin = 215,
            Bindings = new[] { new { Input = "D1", Press = "Right" } },
            Grids = new[] { new { Slot = 1, FirstEvent = 1, Icons = keys, Press = 100,
                Visible = 300, Graphic = 400, PageSize = 19, Next = "D2", Prev = "D3" } }
        });
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, profile);
        var spec = new { Kind = "Go", Address = "192.0.2.2", IpId = "40", Room = 101,
            Project = "Grid", ProfileJson = profile };
        var panels = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { spec }));
        using var stream = new MemoryStream();
        var now = DateTime.UnixEpoch;
        var session = new CipSession(stream, _ => { }, site, panels.Single()) { UtcNow = () => now };
        string Update(int slot, params byte[] input)
        {
            stream.SetLength(0);
            if (input.Length > 0)
            {
                stream.Write(input);
                stream.Position = 0;
                session.ReadAsync().GetAwaiter().GetResult();
            }
            session.Update("", slot > 0, false, true, slot);
            session.FlushAsync().GetAwaiter().GetResult();
            now = now.AddSeconds(1);
            return Encoding.ASCII.GetString(stream.ToArray(), input.Length, (int)stream.Length - input.Length);
        }

        byte[] init = [5,0,5,0,0,2,3,0];
        Update(1, init);
        var first = Update(1);
        Check(keys.Take(19).All(k => first.Contains(k + ".png")) && !first.Contains(keys[19]), "First grid in one update");
        Check(!Update(1).Contains(".png"), "Idle grid");
        Update(0);
        Update(0);
        var returned = Update(1) + Update(1);
        Check(!returned.Contains(".png"), "Warm page");
        byte[] pageList = [5,0,13,0,0,10,3,35,5,1,0,1,1,44,1,144];
        var list = Update(1, pageList);
        Check(!list.Contains(".png") && list.Contains("\u0003\0+\u0001"), "Page list retains visible D300");
        Update(1, 5,0,9,0,0,6,3,34,5,0,0,0);
        Check(Update(1).Split(".png").Length == 20, "Full refresh replays all visible URLs");
        var last = Update(1, 5,0,6,0,0,3,0,1,0);
        Check(last.Contains(keys[19]) && last.Split(".png").Length == 2, "Short last page");
        var back = Update(1, 5,0,6,0,0,3,0,2,0);
        Check(back.Contains(keys[0]) && back.Split(".png").Length == 2, "Restore only changed URL");
        Update(1, init);
        Check(Update(1).Split(".png").Length == 20, "Resend after init");

        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var png = keys[0] + ".png";
            File.WriteAllBytes(Path.Combine(folder.FullName, png), [137,80,78,71]);
            File.WriteAllBytes(Path.Combine(folder.FullName, "Grid.zip"), [1]);
            using var icons = new ProjectHost(panels, _ => { }, IPAddress.Loopback, 0, _ => spec.Address, true, folder.FullName);
            using var go = new ProjectHost(panels, _ => { }, IPAddress.Loopback, 0, _ => spec.Address, false, folder.FullName);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            foreach (var method in new[] { HttpMethod.Head, HttpMethod.Get })
            {
                using var response = await client.SendAsync(new HttpRequestMessage(method, $"http://127.0.0.1:{icons.BoundPort}/{png}"));
                var cache = response.Headers.CacheControl;
                Check(response.IsSuccessStatusCode && cache.Private && cache.MaxAge == TimeSpan.FromDays(365)
                    && cache.Extensions.Any(e => e.Name == "immutable") && response.Content.Headers.Expires > DateTimeOffset.UtcNow,
                    "Cache only successful versioned icons");
            }
            int port = icons.BoundPort;
            var updated = spec with { ProfileJson = profile.Replace(keys[0], "ffeeddccbbaa") };
            icons.Configure(PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { updated })));
            using var removed = await client.GetAsync($"http://127.0.0.1:{port}/{png}");
            Check(removed.StatusCode == HttpStatusCode.NotFound, "Removed icon still available");
            icons.Configure(panels);
            using var restored = await client.GetAsync($"http://127.0.0.1:{port}/{png}");
            Check(restored.IsSuccessStatusCode && icons.BoundPort == port, "Icon rollback changed listener");
            using var missing = await client.GetAsync($"http://127.0.0.1:{icons.BoundPort}/{keys[1]}.png");
            Check(missing.StatusCode == HttpStatusCode.NotFound && missing.Headers.CacheControl.NoStore, "Missing icon");
            using var project = await client.GetAsync($"http://127.0.0.1:{go.BoundPort}/Grid.zip");
            Check(project.IsSuccessStatusCode && project.Headers.CacheControl.NoStore, "Go archive");
        }
        finally
        {
            folder.Delete(true);
        }
        Console.WriteLine("PASS immediate icon grid, warm joins, paging, reinitialization and HTTP cache isolation");
    }
}
