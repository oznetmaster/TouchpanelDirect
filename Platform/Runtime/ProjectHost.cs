#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime {
    // The join URL is assigned before the player's image format is known.
    // Keep the type with the body so concurrent responses never share headers.
    internal sealed class LiveIcon : MemoryStream
    {
        internal readonly string ContentType;
        internal Action Written, Aborted, HeaderOnly, Revalidated;
        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Exchange(ref Aborted, null)?.Invoke();
            base.Dispose(disposing);
        }
        internal LiveIcon() { ContentType = "image/png"; }
        internal LiveIcon(byte[] data, bool jpeg) : base(data, false)
        {
            ContentType = jpeg ? "image/jpeg" : "image/png";
        }
    }

    // Go projects are restricted to the assigned peer. Only configured icons can be fetched over the LAN.
    // No paths from the HTTP request are used to open a file or resource.
    internal sealed class ProjectHost : IDisposable {
        internal const int Port=49484;
        readonly TcpListener server;
        readonly Func<IPEndPoint,string> identify;
        readonly Action<string> note;
        volatile PanelSpec[] specs;
        volatile bool stopped;
        readonly Dictionary<TcpClient,PanelSpec> active=new Dictionary<TcpClient,PanelSpec>();
        internal const int ICON_PORT = 49482;
        internal const string BlankPath = "/grid-empty-v1.png";
        static readonly byte[] ClearBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAYAAACp8Z5+AAAADElEQVR4nGNgoBwAAABEAAHX40j9AAAAAElFTkSuQmCC");
        private int iconRequests;
        private int blankGets, blankBodies, blankUnchanged;
        internal int IconRequests => Volatile.Read(ref iconRequests);
        volatile HashSet<string> icons;
        readonly string directory;
        internal const string DirectoryPath = "/user/TouchpanelDirect";

        static Stream Open(string directory, string file)
        {
            // file always comes from the validated configuration, never the request path.
            if (file == null || file != Path.GetFileName(file)) return null;
            try
            {
                var path = Path.Combine(directory, file);
                if (!File.Exists(path)) path = Path.Combine(directory, file.ToLowerInvariant());
                if (!File.Exists(path)) return null;
                var limit = file.EndsWith(".png") ? 131072 : file.EndsWith(".xml") ? 1048576 : 67108864;
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true);
                if (stream.Length > 0 && stream.Length <= limit) return stream;
                stream.Dispose();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        internal static bool Available(string name)
        {
            using (var m = Open(DirectoryPath, name + "_Manifest.xml"))
            using (var z = Open(DirectoryPath, name + ".zip")) return m != null && z != null;
        }

        internal ProjectHost(PanelSpec[] panels,Action<string> log,IPAddress bind,int port,Func<IPEndPoint,string> peerAddress,
            bool serveIcons = false, string assetDirectory = null){
            directory = assetDirectory ?? DirectoryPath;
            if (serveIcons) icons = IconPaths(panels);
            identify=peerAddress;
            specs=panels;note=log;
            server=new TcpListener(bind,port);server.Start(serveIcons ? 48 : 12);
            capacity = new SemaphoreSlim(serveIcons ? 48 : 8);
            _ = AcceptAsync();
        }
        internal int BoundPort {get{return ((IPEndPoint)server.LocalEndpoint).Port;}}
        private static HashSet<string> IconPaths(PanelSpec[] panels)
        {
            var icons = new HashSet<string>(StringComparer.Ordinal);
            foreach (var panel in panels)
                foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                {
                    if (grid.AppleStores != null) icons.Add("apple-symbols");
                    foreach (var hash in grid.Icons) icons.Add("/" + hash + ".png");
                    foreach (var artwork in grid.Art ?? Array.Empty<TileGrid.Artwork>())
                        icons.Add("/" + artwork.Icon + ".png");
                }
            return icons;
        }
        internal void Configure(PanelSpec[] panels){
            if (icons != null)
            {
                icons = IconPaths(panels);
                specs = panels;
                return;
            }
            lock(active){
                specs=panels;
                foreach(var c in active.Keys){
                    var current=Find(c);
                    if(!active[c].SameTransport(current))c.Close();
                }
            }
        }
        PanelSpec Find(TcpClient c){
            try{
                if (icons != null) return specs[0];
                var ip=identify((IPEndPoint)c.Client.RemoteEndPoint);
                return Array.Find(specs,p=>p.Go&&p.Address==ip);
            }catch(Exception){return null;}
        }
        // Bound live sockets, not the number of independent HTTP continuations.
        // No connection waits for a different panel's fetch or conversion to finish.
        readonly SemaphoreSlim capacity;
        readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        async Task AcceptAsync(){
            while (!stopped) {
                try { await capacity.WaitAsync(shutdown.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                TcpClient c = null;
                bool handedOff = false;
                try {
                    c = await server.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (active) {
                        if (stopped) return;
                        var spec = Find(c);
                        if (spec == null) continue;
                        active.Add(c,spec);
                    }
                    handedOff = true;
                    _ = HandleAsync(c);
                } catch (Exception) {
                    if (stopped) return;
                    await Task.Delay(150).ConfigureAwait(false);
                } finally {
                    if (!handedOff) { c?.Close(); capacity.Release(); }
                }
            }
        }
        // Only match our own quoted hex tags, with weak comparison for GET/HEAD.
        static bool Matches(string request, string tag)
        {
            foreach (var line in request.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.Length == 0) break;
                if (!line.StartsWith("If-None-Match:", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var item in line.Substring(14).Split(','))
                {
                    var value = item.Trim(' ', '\t');
                    if (value == "*" || value == tag || value == "W/" + tag) return true;
                }
            }
            return false;
        }
        async Task HandleAsync(TcpClient c){
            try{
                // Closing the socket also interrupts runtimes whose async socket
                // operations do not honour a cancellation token after dispatch.
                using var deadline = new CancellationTokenSource();
                using var registration = deadline.Token.Register(c.Close);
                var s=c.GetStream();byte[] bytes=new byte[8192];int n=0;
                DateTime end=DateTime.UtcNow.AddSeconds(4);
                while(n<bytes.Length&&DateTime.UtcNow<end){
                    deadline.CancelAfter(2000);
                    int got=await s.ReadAsync(bytes,n,bytes.Length-n,deadline.Token).ConfigureAwait(false);
                    if(got==0)return;
                    n+=got;
                    var request=Encoding.ASCII.GetString(bytes,0,n);
                    if(request.IndexOf("\r\n\r\n",StringComparison.Ordinal)<0)continue;
                    deadline.CancelAfter(Timeout.Infinite);
                    PanelSpec peer;lock(active)peer=active[c];
                    if(peer==null)return;
                    string file=SelectFile(peer,request.Split('\r')[0]);
                    bool blank = icons != null && file == BlankPath && request.StartsWith("GET ", StringComparison.Ordinal);
                    if (blank) Interlocked.Increment(ref blankGets);
                    using(var body=file==null?null:icons != null && file.StartsWith("/",StringComparison.Ordinal)
                        ? (file==BlankPath ? new LiveIcon(ClearBytes,false) : AppleSymbols.Open(file) ?? await LiveAsync(file).ConfigureAwait(false)) : Open(directory,file)){
                        if (body is LiveIcon headIcon && request.StartsWith("HEAD ",StringComparison.Ordinal))
                        {
                            headIcon.Aborted = null;
                            headIcon.HeaderOnly?.Invoke();
                        }
                        string type=body is LiveIcon live ? live.ContentType : icons != null ? "image/png" : file!=null&&file.EndsWith(".zip")?"application/zip":"application/xml";
                        // Live Roku filenames include the player, app and version.
                        // Site artwork stays private. Never cache project downloads or errors.
                        var now = DateTime.UtcNow;
                        var culture = System.Globalization.CultureInfo.InvariantCulture;
                        string cache = icons != null && body != null
                            ? (body is LiveIcon ? "public" : "private") +
                                ", max-age=31536000, immutable\r\nExpires: " + now.AddDays(365).ToString("R", culture)
                            : "no-store";
                        string validator = "";
                        var icon = body as LiveIcon;
                        bool unchanged = false;
                        if (icon != null)
                        {
                            string tag;
                            using (var sha = System.Security.Cryptography.SHA256.Create())
                                tag = "\"" + BitConverter.ToString(sha.ComputeHash(icon)).Replace("-", "") + "\"";
                            icon.Position = 0;
                            validator = "\r\nETag: " + tag;
                            unchanged = Matches(request, tag);
                        }
                        var protocol = icon != null && request.Split('\r')[0].EndsWith(" HTTP/1.1", StringComparison.Ordinal)
                            ? "HTTP/1.1 " : "HTTP/1.0 ";
                        string head=protocol+(body==null?"404 Not Found":unchanged?"304 Not Modified":"200 OK")+
                            "\r\nDate: "+now.ToString("R", culture)+validator+
                            (unchanged ? "" : "\r\nContent-Type: "+type+"\r\nContent-Length: "+(body==null?0:body.Length))+
                            "\r\nCache-Control: "+cache+"\r\nConnection: close\r\n\r\n";
                        byte[] h=Encoding.ASCII.GetBytes(head);
                        deadline.CancelAfter(4000);
                        await s.WriteAsync(h,0,h.Length,deadline.Token).ConfigureAwait(false);
                        if (unchanged)
                        {
                            if (blank) Interlocked.Increment(ref blankUnchanged);
                            if (request.StartsWith("GET ", StringComparison.Ordinal))
                                icon.Revalidated?.Invoke();
                            return;
                        }
                        if(body!=null&&request.StartsWith("GET ",StringComparison.Ordinal)){
                            int count;
                            while((count=await body.ReadAsync(bytes,0,bytes.Length,deadline.Token).ConfigureAwait(false))>0){
                                if(stopped||DateTime.UtcNow>end.AddSeconds(60))return;
                                deadline.CancelAfter(4000);
                                await s.WriteAsync(bytes,0,count,deadline.Token).ConfigureAwait(false);
                            }
                            if (icons == null) note(peer.Prefix+" served "+file+" "+body.Length); else
                            {
                                if (body is LiveIcon served)
                                {
                                    served.Aborted = null;
                                    served.Written?.Invoke();
                                }
                                Interlocked.Increment(ref iconRequests);
                                if (blank) Interlocked.Increment(ref blankBodies);
                            }
                        }
                    }
                    return;
                }
            }catch(Exception){ /* End this response if the peer leaves or the request fails. */ }
            finally{
                lock(active)active.Remove(c);
                try{c.Close();}
                finally{capacity.Release();}
            }
        }
        internal string LiveStatus
        {
            get
            {
                // One shared URL has no app or panel identifier. The counters
                // describe HTTP activity across the server, not panel renders.
                var status = " | Clear PNG GET " + Volatile.Read(ref blankGets) +
                    " sent " + Volatile.Read(ref blankBodies) + " unchanged " + Volatile.Read(ref blankUnchanged);
                foreach (var panel in specs)
                    foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                        if (grid.IconSummary != null) status += " | "+grid.IconSummary()+grid.History?.Snapshot();
                return status;
            }
        }
        private async Task<Stream> LiveAsync(string path)
        {
            foreach (var panel in specs)
                foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                {
                    var open=grid.LiveImage;
                    if(open==null)continue;
                    var stream=await open(path).ConfigureAwait(false);
                    if (stream != null) return stream;
                }
            return null;
        }
        string SelectFile(PanelSpec spec,string firstLine){
            var r=firstLine.Split(' ');
            if(r.Length!=3||(r[0]!="GET"&&r[0]!="HEAD")||(r[2]!="HTTP/1.1"&&r[2]!="HTTP/1.0"))return null;
            var path=r[1].Split('?')[0];
            if (icons != null && path==BlankPath) return path;
            if (icons != null && path.Length==34 && (path.StartsWith("/roku-",StringComparison.Ordinal) || path.StartsWith("/appl-",StringComparison.Ordinal)) && path.EndsWith(".png",StringComparison.Ordinal)) return path;
            if (icons != null && icons.Contains("apple-symbols") && AppleSymbols.Contains(path)) return path;
            if (icons != null) return path.StartsWith("/",StringComparison.Ordinal) && icons.Contains(path) ? path.Substring(1) : null;
            if (!spec.Go) return null;
            foreach(string suffix in new[]{"_Manifest.xml",".zip"}){
                string file=spec.Project+suffix;
                if(path=="/"+file)return file;
            }
            return null;
        }
        public void Dispose(){
            stopped=true;
            shutdown.Cancel();
            server.Stop();
            TcpClient[] closing;
            lock(active)closing=new List<TcpClient>(active.Keys).ToArray();
            foreach(var c in closing)c.Close();
        }
    }
}
