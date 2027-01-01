// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TouchpanelDirect.Runtime;

internal static class AppleArtworkTests
{
    private const string URL = "https://is1-ssl.mzstatic.com/image/thumb/1/test.jpg";
    private const string ID = "org.example.video";

    private static byte[] Data(string link) => Encoding.UTF8.GetBytes(
        "{\"results\":[{\"bundleId\":\"" + ID + "\",\"artworkUrl100\":\"" + link + "\"}]}");

    private sealed class Store : HttpMessageHandler
    {
        internal int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            bool match = request.RequestUri.Query.Contains("country=gb&entity=tvSoftware");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(match ? Data(URL) : Encoding.UTF8.GetBytes("{\"results\":[]}"))
            });
        }
    }

    private sealed class OrderedStore : HttpMessageHandler
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();
        internal readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string id = request.RequestUri.Query.Split('&')[0].Split('=')[1];
            Calls.Enqueue(id);
            await Release.Task.WaitAsync(token);
            if (id == "example.error") return new HttpResponseMessage(HttpStatusCode.BadGateway);
            bool miss = id == "example.miss" && !request.RequestUri.Query.Contains("entity=tvSoftware");
            var json = miss ? "{\"results\":[]}" :
                "{\"results\":[{\"bundleId\":\"" + id + "\",\"artworkUrl100\":\"" + URL + "\"}]}";
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)};
        }
    }

    private static void CheckOrder()
    {
        var store = new OrderedStore();
        using var resolver = new AppleArtwork(store,0);
        const string list = "au,gb,us";
        foreach(var id in new[]{"com.broadwayhd.appletv","example.miss","example.error","example.visible",
                                "example.hidden","com.broadwayhd.ios"})
            if(resolver.Get(list,id)!="")throw new Exception("I/O blocked or unexpected cache hit");
        if(!SpinWait.SpinUntil(()=>store.Calls.Count>0,3000) || store.Calls.Count!=1)
            throw new Exception("Concurrent initial lookups");
        store.Release.SetResult(true);
        if(!SpinWait.SpinUntil(()=>resolver.Version==4,3000) ||
            resolver.Get(list,"com.broadwayhd.appletv")!=URL ||
            string.Join(",",store.Calls)!="com.broadwayhd.ios,example.miss,example.error,example.visible,example.hidden,example.miss")
            throw new Exception("Lookup order "+string.Join(",",store.Calls));
        Console.WriteLine("PASS ordered Apple lookup, deduplicated BroadwayHD alias, fallback at tail, HTTP failure isolation");
    }

    internal static void Run()
    {
        if (AppleArtwork.Match(Data(URL), ID) != URL || AppleArtwork.Match(Data(URL), "other") != "")
            throw new Exception("Bundle ID match");
        foreach (var invalid in new[] { URL.Replace("https:", "http:"), URL.Replace(".com/", ".com.invalid/"),
            URL.Replace(".com/", ".com:8080/"), URL + "?private", URL + new string('x', 240) })
            if (AppleArtwork.Match(Data(invalid), ID) != "")
                throw new Exception("Untrusted icon URL");

        if (AppleArtwork.ArtworkId("com.broadwayhd.appletv") != "com.broadwayhd.ios" ||
            AppleArtwork.ArtworkId("unknown.appletv") != "unknown.appletv")
            throw new Exception("Artwork-only alias");
        CheckOrder();
        {
            var service = new OrderedStore();
            using var preload = new AppleArtwork(service, 0);
            string[] ids = {"com.apple.Arcade","example.local","com.broadwayhd.appletv","example.later"};
            var grid = new TileGrid { PageSize=3,SubpageCount=2,
                ReadCatalog=()=>Tuple.Create(ids,ids,new Func<string,bool>(_=>false)),
                Art=new[]{new TileGrid.Artwork { Id="example.local",Icon="test" }} };
            preload.PrimeFirstPage(grid);
            if(service.Calls.Count!=0)throw new Exception("No Apple lookup without configured stores");
            grid.AppleStores="au,gb,us";
            preload.PrimeFirstPage(grid);
            preload.PrimeFirstPage(grid);
            service.Release.SetResult(true);
            if(!SpinWait.SpinUntil(()=>preload.Version==1,3000) ||
               preload.Get(grid.AppleStores,ids[2])!=URL || string.Join(",",service.Calls)!="com.broadwayhd.ios")
                throw new Exception("First page cache, local override or lookup limit");
            ids[2]="example.new";
            preload.PrimeFirstPage(grid);
            if(!SpinWait.SpinUntil(()=>preload.Version==2,3000) ||
               string.Join(",",service.Calls)!="com.broadwayhd.ios,example.new")
                throw new Exception("First page change");
            Console.WriteLine("PASS first page metadata only, opt-in, local artwork, duplicate notifications and catalogue change");
        }
        var handler = new Store();
        using var resolver = new AppleArtwork(handler, 0);
        const string stores = "au,gb,us";
        resolver.Get(stores, "com.apple.TVSettings");
        resolver.Get(stores, "org.invalid&private");
        for (int i = 0; i < 50; i++)
            resolver.Get(stores, ID);
        if (!SpinWait.SpinUntil(() => resolver.Version > 0, 3000) || resolver.Get(stores, ID) != URL ||
            resolver.Version != 1 || handler.Calls != 4)
            throw new Exception("Store fallback or duplicate request");
        Console.WriteLine("PASS Apple exact bundle, HTTPS host, length, country and TV fallback, concurrent reuse");
    }
}
