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

namespace TouchpanelDirect.Runtime {
    // Go projects are restricted to the assigned peer. Only configured PNGs can be fetched over the LAN.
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
        readonly HashSet<string> icons;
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
                var stream = File.OpenRead(path);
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
            if (serveIcons)
            {
                icons = new HashSet<string>(StringComparer.Ordinal);
                foreach (var panel in panels)
                    foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                        foreach (var hash in grid.Icons) icons.Add("/" + hash + ".png");
            }
            identify=peerAddress;
            specs=panels;note=log;
            server=new TcpListener(bind,port);server.Start(12);
            new Thread(Serve){IsBackground=true}.Start();
        }
        internal int BoundPort {get{return ((IPEndPoint)server.LocalEndpoint).Port;}}
        internal void Configure(PanelSpec[] panels){
            lock(active){
                specs=panels;
                foreach(var c in active.Keys){
                    var current=Find(c);
                    if(!active[c].Equivalent(current))c.Close();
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
        void Serve(){
            while(!stopped){
                try{
                    var c=server.AcceptTcpClient();
                    lock(active){
                        var spec=Find(c);
                        if(stopped||active.Count>=8||spec==null){c.Close();continue;}
                        active.Add(c,spec);
                    }
                    if(!ThreadPool.QueueUserWorkItem(Handle,c)){lock(active)active.Remove(c);c.Close();}
                }catch(Exception){if(!stopped)Thread.Sleep(150);}
            }
        }
        void Handle(object socket){
            var c=(TcpClient)socket;
            try{
                c.ReceiveTimeout=2000;c.SendTimeout=4000;
                var s=c.GetStream();byte[] bytes=new byte[8192];int n=0;
                DateTime end=DateTime.UtcNow.AddSeconds(4);
                while(n<bytes.Length&&DateTime.UtcNow<end){
                    int got=s.Read(bytes,n,bytes.Length-n);
                    if(got==0)return;
                    n+=got;
                    var request=Encoding.ASCII.GetString(bytes,0,n);
                    if(request.IndexOf("\r\n\r\n",StringComparison.Ordinal)<0)continue;
                    PanelSpec peer;lock(active)peer=active[c];
                    if(peer==null)return;
                    string file=SelectFile(peer,request.Split('\r')[0]);
                    using(var body=file==null?null:Open(directory,file)){
                        string type=icons != null ? "image/png" : file!=null&&file.EndsWith(".zip")?"application/zip":"application/xml";
                        string head="HTTP/1.0 "+(body==null?"404 Not Found":"200 OK")+"\r\nContent-Type: "+type+
                            "\r\nContent-Length: "+(body==null?0:body.Length)+"\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                        byte[] h=Encoding.ASCII.GetBytes(head);s.Write(h,0,h.Length);
                        if(body!=null&&request.StartsWith("GET ",StringComparison.Ordinal)){
                            int count;
                            while((count=body.Read(bytes,0,bytes.Length))>0){
                                if(stopped||DateTime.UtcNow>end.AddSeconds(60))return;
                                s.Write(bytes,0,count);
                            }
                            if (icons == null) note(peer.Prefix+" served "+file+" "+body.Length);
                        }
                    }
                    return;
                }
            }catch(Exception){/* An interrupted download can be retried. */}
            finally{lock(active)active.Remove(c);c.Close();}
        }
        string SelectFile(PanelSpec spec,string firstLine){
            var r=firstLine.Split(' ');
            if(r.Length!=3||(r[0]!="GET"&&r[0]!="HEAD")||(r[2]!="HTTP/1.1"&&r[2]!="HTTP/1.0"))return null;
            var path=r[1].Split('?')[0];
            if (icons != null) return icons.Contains(path) ? path.Substring(1) : null;
            if (!spec.Go) return null;
            foreach(string suffix in new[]{"_Manifest.xml",".zip"}){
                string file=spec.Project+suffix;
                if(path=="/"+file)return file;
            }
            return null;
        }
        public void Dispose(){
            stopped=true;server.Stop();
            lock(active)foreach(var c in active.Keys)c.Close();
        }
    }
}
