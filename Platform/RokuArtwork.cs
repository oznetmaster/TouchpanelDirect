// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace TouchpanelDirect.Runtime
{
    // Owned by one bridge. Only an actual HTTP request starts a download.
    // Each response gets its own position and callbacks, never a shared stream.
    internal sealed class ArtworkWindow : IDisposable
    {
        private sealed class Payload
        {
            internal byte[] Bytes;
            internal bool Jpeg;
        }
        private sealed class Entry
        {
            internal Lazy<Task<Payload>> Work;
            internal long Expires;
            internal long ReclaimAfter;
            internal int Size;
        }
        private readonly Dictionary<string,Entry> entries = new Dictionary<string,Entry>(StringComparer.Ordinal);
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly System.Threading.Timer expiry;
        private readonly int lifetime, tileLifetime;
        private int bytes;
        private bool closed;
        internal ArtworkWindow(int milliseconds=30000, int tileMilliseconds=300000)
        {
            lifetime=milliseconds;
            tileLifetime=Math.Max(lifetime,tileMilliseconds);
            expiry=new System.Threading.Timer(_=>Purge(),null,Timeout.Infinite,Timeout.Infinite);
        }
        private void Purge()
        {
            lock(entries)
            {
                if(closed)return;
                long now=clock.ElapsedMilliseconds, next=long.MaxValue;
                foreach(var pair in new List<KeyValuePair<string,Entry>>(entries))
                {
                    long end=pair.Value.Expires;
                    if(end==0)continue;
                    if(end>now){next=Math.Min(next,end);continue;}
                    entries.Remove(pair.Key);
                    bytes-=pair.Value.Size;
                }
                if(next!=long.MaxValue)expiry.Change((int)(next-now),Timeout.Infinite);
            }
        }
        // A completed, versioned tile can survive the short sharing window,
        // but must yield to new work before it can crowd out active panels.
        // Caller holds entries. Never evict a pending load or a fresh result.
        private bool ReclaimOldest()
        {
            long now=clock.ElapsedMilliseconds, oldest=long.MaxValue;
            string victim=null;
            foreach(var pair in entries)
            {
                long due=pair.Value.ReclaimAfter;
                if(due>0 && due<=now && due<oldest){oldest=due;victim=pair.Key;}
            }
            if(victim==null)return false;
            bytes-=entries[victim].Size;
            entries.Remove(victim);
            return true;
        }
        internal Task<LiveIcon> OpenAsync(string key,Func<Task<LiveIcon>> load,out bool shared,bool retainTile=false)
        {
            Entry entry;
            lock(entries)
            {
                if(closed)throw new ObjectDisposedException(nameof(ArtworkWindow));
                Purge();
                shared=entries.TryGetValue(key,out entry);
                if(!shared && (entries.Count<48 || ReclaimOldest()))
                {
                    entry=new Entry{ Work=new Lazy<Task<Payload>>(async ()=>{
                        using(var image=await load().ConfigureAwait(false))
                            return new Payload{Bytes=image.ToArray(),Jpeg=image.ContentType=="image/jpeg"};
                    })};
                    entries.Add(key,entry);
                }
            }
            return entry==null ? load() : ReadEntryAsync(key,entry,retainTile);
        }
        private async Task<LiveIcon> ReadEntryAsync(string key, Entry entry,bool retainTile)
        {
            Payload payload;
            try{payload=await entry.Work.Value.ConfigureAwait(false);}
            catch
            {
                lock(entries)if(entries.TryGetValue(key,out var old)&&ReferenceEquals(old,entry))entries.Remove(key);
                throw;
            }
            lock(entries)
            {
                if(!closed && entry.Expires==0 && entries.TryGetValue(key,out var current)&&ReferenceEquals(current,entry))
                {
                    int length=payload.Bytes.Length;
                    const int maxBytes=2097152;
                    if(length>0 && length<=maxBytes)
                        while(length>maxBytes-bytes && ReclaimOldest()) { }
                    if(length==0 || length>maxBytes-bytes)entries.Remove(key);
                    else
                    {
                        bytes+=length;entry.Size=length;
                        long now=clock.ElapsedMilliseconds;
                        entry.Expires=now+(retainTile ? tileLifetime : lifetime);
                        if(retainTile)entry.ReclaimAfter=now+lifetime;
                        Purge();
                    }
                }
            }
            return new LiveIcon(payload.Bytes,payload.Jpeg);
        }
        public void Dispose()
        {
            lock(entries){closed=true;entries.Clear();bytes=0;expiry.Dispose();}
        }
    }
    internal sealed class RokuArtwork
    {
        private sealed class Index
        {
            internal readonly Dictionary<string,string> Sources = new Dictionary<string,string>(StringComparer.Ordinal);
            internal readonly Dictionary<string,string> Paths = new Dictionary<string,string>(StringComparer.Ordinal);
            internal readonly Dictionary<string,string> Apps = new Dictionary<string,string>(StringComparer.Ordinal);
        }

        private readonly TileGrid grid;
        private readonly bool apple;
        private readonly string endpoint, scope;
        private readonly Func<string,Task<Tuple<byte[],string>>> read;
        private volatile Index current = new Index();
        private readonly object gate = new object();
        // Per grid, keyed by the exact versioned URL path. No image bytes.
        // Only the latest request can commit a successful HTTP write.
        private readonly Dictionary<string, object> requests = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly HashSet<string> completed = new HashSet<string>(StringComparer.Ordinal);
        private object lastCatalog;
        private bool busy;
        private DateTime next;
        private int revision, converted, pngCount, jpegCount, failures;
        private int firstRequest;
        private string firstTiming = "", latestTiming = "";
        private string lastFailure = "";
        internal string Summary => (apple ? "Apple relay " + scope + " " : "Roku art " + scope + " ") + current.Apps.Count + " mapped " + converted +
            " converted " + pngCount + " PNG " + jpegCount + " JPEG " + failures + " failed " + sharedCount + " shared " + lastFailure + Coverage() + firstTiming + latestTiming;

        private string Coverage()
        {
            var ids = grid.Catalog()?.Item1;
            var index = current;
            if (ids == null || index.Paths.Count == 0) return "";
            var s = new StringBuilder(" slots ");
            lock (gate)
                for (int i = 0; i < Math.Min(ids.Length, 48); i++)
                    s.Append(!index.Paths.TryGetValue(ids[i], out var path) ? '-' :
                        completed.Contains(path) ? '1' : '0');
            return s.ToString();
        }

        internal RokuArtwork(TileGrid target, string host, Func<string,Tuple<byte[],string>> fetch = null, string panel = "",
            Func<string,string> appleLookup = null, Func<int> appleVersion = null, ArtworkWindow window = null,
            Func<string,Task<Tuple<byte[],string>>> fetchAsync = null)
        {
            this.window=window;
            grid = target;
            scope = panel;
            apple = appleLookup != null;
            endpoint = "http://" + grid.RokuHost + ":8060/query/";
            read = fetchAsync ?? ReadAsync;
            if (fetch != null) read = path => Task.FromResult(fetch(path));
            grid.ResolveIcon = id =>
            {
                string path;
                if (apple) path = MapApple(id, appleLookup(id));
                else { Refresh(); current.Paths.TryGetValue(id, out path); }
                return !string.IsNullOrEmpty(path)
                    ? "http://" + host + ":" + ProjectHost.ICON_PORT + path : "";
            };
            grid.IconRevision = appleVersion ?? (() => Volatile.Read(ref revision));
            grid.LiveImage = ServeAsync;
            // On exit keep successful writes, just like Channel Up/Down.
            // A late callback from a previous visit must not mark a tile ready.
            grid.LeaveRokuPage = () => { lock (gate) requests.Clear(); };
            grid.RokuRequested = url =>
            {
                var path = url.Substring(url.LastIndexOf('/'));
                lock (gate) return requests.ContainsKey(path);
            };
            grid.RokuPrepared = url =>
            {
                var path = url.Substring(url.LastIndexOf('/'));
                lock (gate) return completed.Contains(path);
            };
            grid.IconSummary = () => Summary;
        }

        // Only AppleArtwork.Match provides a CDN address. The HTTP client can
        // request a mapped token but can never supply a destination URL.
        private readonly ArtworkWindow window;
        private int sharedCount;
        private string FormatKey => grid.SubpageCount > 0 ? (apple ? "/fit1-jpeg-upright" : "/fit1-triangle11-native-jpeg") : "";
        private string MapApple(string id, string address)
        {
            if (string.IsNullOrEmpty(address)) return "";
            var list = grid.Catalog()?.Item1;
            if (list == null || Array.IndexOf(list, id) < 0) return "";
            lock (gate)
            {
                var prior = current;
                if (prior.Paths.TryGetValue(id, out var known) && prior.Sources[known] == address)
                    return known;
                string path;
                using (var sha = SHA256.Create())
                {
                    string key = grid.Player + "/" + id + "/" + address + "/" + scope + FormatKey;
                    path = "/appl-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)),0,12)
                        .Replace("-","").ToLowerInvariant() + ".png";
                }
                var result = new Index();
                foreach (var entry in prior.Paths)
                {
                    if (entry.Key == id || Array.IndexOf(list, entry.Key) < 0)
                    {
                        requests.Remove(entry.Value);
                        completed.Remove(entry.Value);
                        continue;
                    }
                    result.Paths[entry.Key] = entry.Value;
                    result.Apps[entry.Value] = entry.Key;
                    result.Sources[entry.Value] = prior.Sources[entry.Value];
                }
                result.Paths[id] = path;
                result.Apps[path] = id;
                result.Sources[path] = address;
                current = result;
                return path;
            }
        }

        private void Refresh()
        {
            var catalog = grid.Catalog();
            if (catalog == null) return;
            lock (gate)
            {
                if (busy || (ReferenceEquals(catalog, lastCatalog) && DateTime.UtcNow < next)) return;
                busy = true;
                lastCatalog = catalog;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = new Index();
                    var ids = new HashSet<string>(catalog.Item1, StringComparer.Ordinal);
                    using (var bytes = new MemoryStream((await read("apps").ConfigureAwait(false)).Item1))
                    using (var xml = XmlReader.Create(bytes, new XmlReaderSettings {
                        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144 }))
                    using (var sha = SHA256.Create())
                    {
                        while (xml.Read())
                        {
                            if (xml.NodeType != XmlNodeType.Element || xml.Name != "app") continue;
                            var id = xml.GetAttribute("id");
                            var version = xml.GetAttribute("version");
                            if (string.IsNullOrEmpty(id) || id.Length > 20 || !ids.Contains(id) ||
                                !Array.TrueForAll(id.ToCharArray(), c => c >= '0' && c <= '9') ||
                                string.IsNullOrEmpty(version) || version.Length > 80) continue;
                            var key = grid.Player + "/" + endpoint + id + "/" + version + "/native3/" + scope + FormatKey;
                            string token = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)),0,12)
                                .Replace("-","").ToLowerInvariant();
                            string path = "/roku-" + token + ".png";
                            result.Paths[id] = path;
                            result.Apps[path] = id;
                            result.Sources[path] = grid.Player + "/" + endpoint + id + "/" + version + "/native3" + FormatKey;
                        }
                    }
                    if (ReferenceEquals(grid.Catalog(),catalog))
                    {
                        lock (gate)
                        {
                            // A periodic catalogue refresh or reorder is not an artwork change.
                            // Drop retired paths so a reinstalled app starts unconfirmed.
                            completed.RemoveWhere(path => !result.Apps.ContainsKey(path));
                            foreach (var path in new List<string>(requests.Keys))
                                if (!result.Apps.ContainsKey(path)) requests.Remove(path);
                            current = result;
                        }
                    }
                    lock (gate) next = DateTime.UtcNow.AddMinutes(5);
                }
                catch(Exception ex)
                {
                    Fail("catalog", ex);
                    lock (gate) next = DateTime.UtcNow.AddSeconds(30);
                }
                finally
                {
                    lock (gate) busy = false;
                    Interlocked.Increment(ref revision);
                    grid.SignalChange();
                }
            });
        }

        private void Fail(string where, Exception ex)
        {
            Interlocked.Increment(ref failures);
            lastFailure = where + "/" + ex.GetBaseException().GetType().Name;
        }

        private async Task<Tuple<byte[],string>> ReadAsync(string resource)
        {
            var req = (HttpWebRequest)WebRequest.Create(apple ? resource : endpoint + resource);
            req.AllowAutoRedirect = false;
            req.Proxy = null;
            req.Timeout = req.ReadWriteTimeout = 2800;
            req.KeepAlive = false;
            int limit = resource == "apps" ? 262144 : 524288;
            using var deadline = new CancellationTokenSource(2800);
            using var registration = deadline.Token.Register(req.Abort);
            using (var response = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
            using (var input = response.GetResponseStream())
            using (var body = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                    throw new InvalidDataException();
                byte[] part = new byte[8192];
                int n;
                while ((n = await input.ReadAsync(part,0,part.Length,deadline.Token).ConfigureAwait(false)) > 0)
                {
                    if (body.Length + n > limit) throw new InvalidDataException();
                    body.Write(part,0,n);
                }
                return Tuple.Create(body.ToArray(), response.ContentType);
            }
        }

        // Bound processor work independently of the temporary shared response bytes.
        private static readonly SemaphoreSlim slots = new SemaphoreSlim(1,1);
        // One attempt per loaded conversion pipeline, independent of bridge restarts.
        private static int scheduled, realConversion;
#if NET10_0_OR_GREATER
        internal static Action<ThreadPriority> Warmed;
#endif
        internal static void WarmOnStartup()
        {
            if (Interlocked.Exchange(ref scheduled,1)!=0) return;
            if (Volatile.Read(ref realConversion)!=0) return;
            try
            {
                var worker=new Thread(WarmOnce) { IsBackground=true, Priority=ThreadPriority.BelowNormal };
                worker.Start();
            }
            catch(Exception) { /* Optional warm-up. A normal request can retry. */ }
        }

        private static void WarmOnce()
        {
            try
            {
                // Never wait in front of a real request or occupy a second slot.
                if (!slots.Wait(0)) return;
                try
                {
                    if (Volatile.Read(ref realConversion)!=0) return;
                    // A solid 160 x 120 WebP exercises decode, downscale, padding and PNG.
                    var bytes=Convert.FromBase64String("UklGRmgAAABXRUJQVlA4IFwAAABQBwCdASqgAHgAPm02mUmkIqKhIGgAgA2JaW7hdUAAQONVSbJiHVUmyYh1VJsmIdVSbJiHVUmyYh1VJsmIdVSbJiDAAP7+/Lv/xd2I4yeH3J+jfNIcVHAAAAAAAA==");
                    using(var tile=ConvertWebP(bytes,true,true))
                    {
                        if(tile.Length==0 || tile.ReadByte()!=137)throw new InvalidDataException();
#if NET10_0_OR_GREATER
                        Warmed?.Invoke(Thread.CurrentThread.Priority);
#endif
                    }
                }
                finally { slots.Release(); }
            }
            catch(Exception) { /* Optional warm-up. A normal request can retry. */ }
        }

        private static void Take(){
            Volatile.Write(ref realConversion,1);
            if(!slots.Wait(4000))throw new TimeoutException();
        }
        private static void Give(){
            slots.Release();
        }
        // Limit in-flight cold buffers independently of client connections.
        // Coalesced and already cached responses never enter this lane.
        private static readonly SemaphoreSlim cold = new SemaphoreSlim(4,4);
        private static readonly Queue<Action> conversions = new Queue<Action>();
        private static bool workerActive;

        internal static Task<LiveIcon> ConvertAsync(Func<LiveIcon> convert)
        {
            var result=new TaskCompletionSource<LiveIcon>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock(conversions)
            {
                if(!workerActive)
                {
                    // No inherited request context on the shared CPU worker.
                    var thread=new Thread(Work){ IsBackground=true };
                    if(ExecutionContext.IsFlowSuppressed()) thread.Start();
                    else using(ExecutionContext.SuppressFlow()) thread.Start();
                    workerActive=true;
                }
                conversions.Enqueue(() => {
                    try { result.SetResult(convert()); }
                    catch(Exception ex){ result.TrySetException(ex); }
                });
                Monitor.Pulse(conversions);
            }
            return result.Task;
        }
        private static void Work()
        {
            while(true)
            {
                Action next;
                lock(conversions)
                {
                    if(conversions.Count==0)Monitor.Wait(conversions,5000);
                    if(conversions.Count==0){workerActive=false;return;}
                    next=conversions.Dequeue();
                }
                next();
            }
        }
        private async Task<Stream> ServeAsync(string path)
        {
            var index = current;
            if (!index.Apps.TryGetValue(path,out var id)) return null;
            var catalog = grid.Catalog();
            int position = catalog == null ? -1 : Array.IndexOf(catalog.Item1,id);
            if (position < 0) return null;
            var request = new object();
            lock (gate)
            {
                if (!current.Apps.ContainsKey(path)) return null;
                requests[path] = request;
                completed.Remove(path);
            }
            var trace = grid.History;
            int number = trace?.Begin(position, path) ?? 0;
            var watch = Stopwatch.StartNew();
            bool first = Interlocked.Exchange(ref firstRequest, 1) == 0;
            string phase = "fetch";
            try
            {
                long fetchMs=0;
                bool transcoded=false, shared=false;
                async Task<LiveIcon> Load()
                {
                    await cold.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var reply=await read(apple ? index.Sources[path] : "icon/" + id).ConfigureAwait(false);
                        fetchMs=watch.ElapsedMilliseconds;
                        phase="format";
                        return await ConvertAsync(()=>Prepare(reply.Item1,reply.Item2,out transcoded,grid.SubpageCount>0,!apple))
                            .ConfigureAwait(false);
                    }
                    finally { cold.Release(); }
                }
                var work=window==null ? Load() : window.OpenAsync(
                    apple ? "apple/"+index.Sources[path]+FormatKey : "roku/"+index.Sources[path],Load,out shared,
                    retainTile:grid.SubpageCount>0);
                var image=await work.ConfigureAwait(false);
                string timing=shared ? "shared "+watch.ElapsedMilliseconds+"ms" :
                    "fetch+format "+fetchMs+"+"+(watch.ElapsedMilliseconds-fetchMs)+"ms";
                if(first)firstTiming=" first "+timing;
                latestTiming=" latest "+timing;
                if (trace != null)
                {
                    image.Aborted = () => trace.End(number, "aborted");
                    image.HeaderOnly = () => trace.End(number, "head");
                }
                void Complete(string outcome)
                {
                    image.Aborted = null;
                    bool accepted;
                    lock (gate)
                    {
                        accepted = requests.TryGetValue(path, out var active) && ReferenceEquals(active, request);
                        if (accepted) completed.Add(path);
                    }
                    trace?.End(number, accepted ? outcome : "stale");
                }
                image.Written = () => Complete("wrote");
                image.Revalidated = () => Complete("validated");
                if(shared)Interlocked.Increment(ref sharedCount);
                else if (transcoded) Interlocked.Increment(ref converted);
                else if (image.ContentType == "image/jpeg") Interlocked.Increment(ref jpegCount);
                else Interlocked.Increment(ref pngCount);
                return image;
            }
            catch (Exception ex) { Fail(phase,ex); trace?.End(number, "failed"); return null; }
        }

        internal static LiveIcon Prepare(byte[] data, string contentType, out bool transcoded, bool fit = false, bool fastWebp = false)
        {
            transcoded = false;
            if (data == null || data.Length < 30 || data.Length > 524288) throw new InvalidDataException();
            string mime = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
            if (mime == "image/jpg") mime = "image/jpeg";
            bool webp = Encoding.ASCII.GetString(data,0,4) == "RIFF" && Encoding.ASCII.GetString(data,8,4) == "WEBP";
            bool png = data[0] == 137 && Encoding.ASCII.GetString(data,1,7) == "PNG\r\n\u001a\n";
            bool jpeg = data[0] == 255 && data[1] == 216 && data[2] == 255;
            string actual = webp ? "image/webp" : png ? "image/png" : jpeg ? "image/jpeg" : null;
            if (actual == null || (mime != "" && mime != "application/octet-stream" && mime != actual))
                throw new InvalidDataException();

            if (png || jpeg)
            {
                // Read dimensions without decoding pixels or rewriting native files.
                if (png && Encoding.ASCII.GetString(data,data.Length-8,4) != "IEND" ||
                    jpeg && (data[data.Length-2] != 255 || data[data.Length-1] != 217))
                    throw new InvalidDataException();
                var config = png ? new Configuration(new PngConfigurationModule()) :
                    new Configuration(new JpegConfigurationModule());
                bool sameSize;
                using (var input = new MemoryStream(data,false))
                    sameSize=CheckBounds(config,input,jpeg && fit && !fastWebp);
                // Opaque, already fitted JPEG files can be scaled by the panel.
                // Preserve the old fit for other shapes, orientation changes and PNG alpha.
                if (!fit || (jpeg && sameSize)) return new LiveIcon(data, jpeg);
                Take();
                try
                {
                    transcoded = true;
                    config.MaxDegreeOfParallelism = 1;
                    using (var image = Image.Load<Rgba32>(config, data))
                        return FitTile(image);
                }
                finally { Give(); }
            }

            if (Encoding.ASCII.GetString(data,12,4) == "VP8X" && (data[20]&2) != 0)
                throw new InvalidDataException();
            Take();
            try
            {
                transcoded = true;
                return ConvertWebP(data,fit,fastWebp);
            }
            finally { Give(); }
        }

        private static bool CheckBounds(Configuration config, Stream input, bool allowUpright=false)
        {
            var info = Image.Identify(config,input);
            if (info == null || info.Width < 1 || info.Height < 1 || info.Width > 1024 || info.Height > 1024)
                throw new InvalidDataException();
            if(info.Height!=100 || info.Width<100 || info.Width>133)return false;
            var exif=info.Metadata.ExifProfile;
            if(exif==null)return true;
            if(!allowUpright)return false;
            var orientation=exif.GetValue(ExifTag.Orientation);
            return exif.InvalidTags.Count==0 && (orientation==null || orientation.Value==1);
        }

        // Fixed-point separable Triangle. Each row of weights adds to 2048,
        // so a channel is bounded by 255*2048*2048 even after both passes.
        private sealed class TriangleAxis
        {
            internal readonly int[] First, Count, Coeff;
            internal readonly int Stride;
            internal TriangleAxis(int src, int dst)
            {
                double scale=(double)src/dst;
                Stride=(int)Math.Ceiling(2*scale)+1;
                First=new int[dst];
                Count=new int[dst];
                Coeff=new int[dst*Stride];
                for(int i=0;i<dst;i++)
                {
                    double c=(i+.5)*scale-.5;
                    int lo=Math.Max(0,(int)Math.Ceiling(c-scale));
                    int hi=Math.Min(src-1,(int)Math.Floor(c+scale));
                    First[i]=lo;
                    Count[i]=hi-lo+1;
                    double sum=0;
                    for(int j=lo;j<=hi;j++)sum+=Math.Max(0,scale-Math.Abs(c-j));
                    int previous=0;
                    double partial=0;
                    for(int j=lo;j<=hi;j++)
                    {
                        partial+=Math.Max(0,scale-Math.Abs(c-j));
                        int cumulative=(int)(partial*2048/sum+.5);
                        Coeff[i*Stride+j-lo]=cumulative-previous;
                        previous=cumulative;
                    }
                }
            }
        }

        // A bounded rolling window of horizontal rows avoids a full floating point
        // intermediate. Composite onto the same solid pad colour before filtering.
        private static Image<Rgba32> Reduce(Image<Rgba32> input,int width,int height)
        {
            var xs=new TriangleAxis(input.Width,width);
            var ys=new TriangleAxis(input.Height,height);
            int pitch=3*width;
            var rows=new int[ys.Stride*pitch];
            var sum=new int[pitch];
            var target=new Image<Rgba32>(input.GetConfiguration(),width,height);
            try
            {
                input.ProcessPixelRows(target,(src,dst)=>{
                    int ready=-1;
                    for(int y=0;y<height;y++)
                    {
                        Array.Clear(sum,0,pitch);
                        for(int k=0;k<ys.Count[y];k++)
                        {
                            int sy=ys.First[y]+k;
                            int offset=(sy%ys.Stride)*pitch;
                            if(sy>ready)
                            {
                                var row=src.GetRowSpan(sy);
                                for(int x=0;x<width;x++)
                                {
                                    int r=0,g=0,b=0;
                                    int start=xs.First[x], pos=x*xs.Stride;
                                    for(int j=0;j<xs.Count[x];j++)
                                    {
                                        var px=row[start+j];
                                        int w=xs.Coeff[pos+j],a=px.A;
                                        if(a==255){r+=w*px.R;g+=w*px.G;b+=w*px.B;}
                                        else
                                        {
                                            r+=w*((px.R*a+24*(255-a)+127)/255);
                                            g+=w*((px.G*a+30*(255-a)+127)/255);
                                            b+=w*((px.B*a+36*(255-a)+127)/255);
                                        }
                                    }
                                    int q=offset+3*x;
                                    rows[q]=r;rows[q+1]=g;rows[q+2]=b;
                                }
                                ready=sy;
                            }
                            int weight=ys.Coeff[y*ys.Stride+k];
                            for(int i=0;i<pitch;i++)sum[i]+=weight*rows[offset+i];
                        }
                        var dest=dst.GetRowSpan(y);
                        const int half=1<<21;
                        for(int x=0;x<width;x++)
                        {
                            int q=3*x;
                            dest[x]=new Rgba32((byte)((sum[q]+half)>>22),
                                (byte)((sum[q+1]+half)>>22),(byte)((sum[q+2]+half)>>22),255);
                        }
                    }
                });
                return target;
            }
            catch {target.Dispose();throw;}
        }

        // Preserve the whole mark. Keep square to 4:3 artwork at its native
        // aspect, and pad unusually tall or wide logos to the nearest limit.
        internal static LiveIcon FitTile(Image<Rgba32> image, bool fastWebp=false)
        {
            if (image.Frames.Count != 1) throw new InvalidDataException();
            int height = 100;
            int width = Math.Max(height, Math.Min(133, (image.Width*height + image.Height/2)/image.Height));
            // Only reductions filling the entire tile. Retain the existing
            // aspect-fit code for padding and any enlargement.
            double scale=Math.Min((double)width/image.Width,(double)height/image.Height);
            // The fixed-point lane is qualified for 1.5x to 5x reductions only.
            if(fastWebp && scale>=0.2 && scale<=2.0/3 && Math.Round(image.Width*scale)==width &&
                Math.Round(image.Height*scale)==height)
            {
                using(var reduced=Reduce(image,width,height))
                    return EncodeTile(reduced);
            }
            var background = Color.FromRgb(24, 30, 36);
            image.Mutate(op => op.Resize(new ResizeOptions { Size = new Size(width,height),
                Mode = ResizeMode.Pad, PadColor = background, Sampler = KnownResamplers.Triangle })
                .BackgroundColor(background));
            return EncodeTile(image);
        }

        private static LiveIcon EncodeTile(Image<Rgba32> image)
        {
            var result = new LiveIcon();
            image.Save(result, new PngEncoder { CompressionLevel = PngCompressionLevel.Level1 });
            result.Position = 0;
            return result;
        }

        private static LiveIcon ConvertWebP(byte[] data, bool fit, bool fastWebp)
        {
            var cfg = new Configuration(new WebpConfigurationModule(), new PngConfigurationModule()) { MaxDegreeOfParallelism = 1 };
            using (var input = new MemoryStream(data,false))
            {
                CheckBounds(cfg,input);
                input.Position = 0;
                using (var image = Image.Load<Rgba32>(cfg,input,new WebpDecoder { IgnoreMetadata=true }))
                {
                    if (fit) return FitTile(image,fastWebp);
                    if (image.Width>152 || image.Height>104)
                        image.Mutate(o=>o.Resize(new ResizeOptions { Size=new Size(152,104), Mode=ResizeMode.Max, Sampler=KnownResamplers.Triangle }));
                    var buffer = new LiveIcon();
                    image.Save(buffer,new PngEncoder { CompressionLevel=PngCompressionLevel.Level1 });
                    buffer.Position=0;
                    return buffer;
                }
            }
        }
    }
}
