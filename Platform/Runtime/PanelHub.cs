using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TouchpanelDirect.Runtime {
    internal sealed class PanelConnection {
        internal readonly PanelSpec Spec;
        internal PanelConnection Gateway;
        internal PanelSpec[] Members;
        internal MediaView LastView;
        internal bool LastWarning;

        // Only the connection's CIP loop accesses this selection. Never change
        // another panel's page or pretend that Home selected a media source.
        private MediaView selection;
        private MediaView original;

        internal MediaView Display(MediaView home)
        {
            if (original != home)
                ClearSelection();

            return selection ?? home;
        }

        private void ClearSelection()
        {
            selection = null;
            original = null;
        }

        internal string Command(string action, MediaView home, int activeSlot, string power)
        {
            Display(home);
            if (action == "Main" || action == "PowerOff" || action == "SelectSource")
                ClearSelection();

            if (action == "TogglePower")
            {
                bool local = selection != null;
                ClearSelection();
                if (local && power != "PowerOff")
                    return "Main";

                action = power;
            }

            if (action.StartsWith("Route.", StringComparison.Ordinal))
            {
                ClearSelection();
                int slot = int.Parse(action.Substring(6), System.Globalization.CultureInfo.InvariantCulture);
                var source = Array.Find(Spec.Map.Sources, item => item.Slot == slot);
                if (source != null && source.ControlOnly)
                {
                    original = home;
                    selection = new MediaView(source.Name, slot);
                    return "Inactive";
                }
            }

            return Spec.Map.Route(action, selection?.PageSlot ?? activeSlot);
        }
        internal readonly TcpClient Client;
        internal volatile string State="Signing on";
        internal PanelConnection(PanelSpec spec,TcpClient c){Spec=spec;Client=c;}
    }
    // Accept independently of the individual sign-ons and panel read loops.
    // Never call into Home or log while holding the registry lock.
    internal sealed class PanelHub : IDisposable {
        internal const int Port=49483;
        readonly object gate=new object();
        readonly Dictionary<int,PanelConnection> sessions=new Dictionary<int,PanelConnection>();
        readonly Dictionary<int,PanelConnection> pending=new Dictionary<int,PanelConnection>();
        internal Func<PanelSpec,int,bool> ControlUnavailable;
        readonly Action<string> note;
        readonly Func<PanelSpec,MediaView> view;
        readonly Func<OutputFrame> weather;
        internal volatile Func<PanelSpec, InputHistory> Capture;
        readonly Func<PanelConnection, string, bool, string, string> mapped;
        readonly IPAddress bind;
        readonly int cipPort,httpPort;
        readonly Func<IPEndPoint,string> identify;
        PanelSpec[] specs=new PanelSpec[0];
        TcpListener listener;
        ProjectHost host;
        int connections,signons,repairs,errors,restarts;
        bool stopped;
        internal PanelHub(Action<string> log,Func<PanelSpec,MediaView> read,Func<OutputFrame> frame,
            Func<PanelConnection, string, bool, string, string> button,IPAddress address,int cip,int http,Func<IPEndPoint,string> peerAddress=null){
            identify=peerAddress??(ep=>ep.Address.ToString());
            note=log;view=read;weather=frame;mapped=button;bind=address;cipPort=cip;httpPort=http;
        }
        internal int BoundPort {get{lock(gate)return ((IPEndPoint)listener.LocalEndpoint).Port;}}
        internal int WebPort {get{lock(gate)return host==null?0:host.BoundPort;}}
        static bool Same(Dictionary<int,PanelConnection> table,PanelConnection c){
            PanelConnection found;
            return table.TryGetValue(c.Spec.Id,out found)&&c==found;
        }
        internal bool Current(PanelConnection c){lock(gate)return !stopped&&Same(sessions,c.Gateway ?? c);}
        void Prune(Dictionary<int,PanelConnection> table){
            foreach(var c in new List<PanelConnection>(table.Values)){
                if (c.Members == null && Array.Exists(specs, p => c.Spec.Equivalent(p)))
                    continue;
                if (c.Members != null && Array.FindAll(specs, p => p.Id == c.Spec.Id).Length == c.Members.Length &&
                    Array.TrueForAll(c.Members, old => Array.Exists(specs, p => old.Equivalent(p))))
                    continue;
                table.Remove(c.Spec.Id);c.Client.Close();restarts++;
            }
        }
        internal void Configure(PanelSpec[] next){
            lock(gate){
                if(stopped)return;
                specs=next;
                Prune(sessions);Prune(pending);
                if(!Array.Exists(specs,p=>p.Go)){
                    if(host!=null){host.Dispose();host=null;}
                }else if(host!=null)host.Configure(specs);
                if(specs.Length==0){
                    if(listener!=null){listener.Stop();listener=null;}
                    return;
                }
                if(listener==null){
                    var s=new TcpListener(bind,cipPort);
                    s.Start(16);listener=s;
                    new Thread(delegate(){Accept(s);}){IsBackground=true}.Start();
                }
                if(host==null&&Array.Exists(specs,p=>p.Go))host=new ProjectHost(specs,note,bind,httpPort,identify);
            }
        }
        internal string Summary(){
            lock(gate){
                var parts=new List<string>();
                foreach(var spec in specs){
                    PanelConnection c;
                    string state=sessions.TryGetValue(spec.Id,out c)||pending.TryGetValue(spec.Id,out c)?c.State:"Waiting";
                    if (spec.Rf != 0 && state == "Ready")
                        state = "GatewayOnline";
                    parts.Add(spec.Prefix+" "+state+" R"+spec.Room+" "+spec.Description);
                }
                return string.Join(", ",parts.ToArray())+" HTTP "+WebPort+" connections "+connections+" signed "+signons+
                    " corrected "+repairs+" errors "+errors+" restarted "+restarts;
            }
        }
        void Accept(TcpListener s){
            while(true){
                TcpClient client=null;
                try{
                    client=s.AcceptTcpClient();
                    string ip=identify((IPEndPoint)client.Client.RemoteEndPoint);
                    PanelConnection c;
                    lock(gate){
                        if(listener!=s){client.Close();return;}
                        var spec=Array.Find(specs,p=>p.Address==ip);
                        if(spec==null||pending.ContainsKey(spec.Id)){client.Close();continue;}
                        c = new PanelConnection(spec, client);
                        if (spec.Rf != 0)
                            c.Members = Array.FindAll(specs, p => p.Id == spec.Id);
                        pending.Add(spec.Id, c);
                        connections++;
                    }
                    try{new Thread(delegate(){Run(c);}){IsBackground=true}.Start();}
                    catch{lock(gate)if(Same(pending,c))pending.Remove(c.Spec.Id);throw;}
                }catch(Exception){
                    if(client!=null)client.Close();
                    lock(gate)if(listener!=s)return;
                    Thread.Sleep(150);
                }
            }
        }
        void Run(PanelConnection c){
            var spec=c.Spec;var client=c.Client;
            try{
                client.NoDelay=true;client.ReceiveTimeout=4500;client.SendTimeout=2500;
                using(var n=client.GetStream()){
                    CipSession cip;
                    Dictionary<int, PanelConnection> children = null;
                    if (c.Members == null)
                    {
                        cip = new CipSession(n, note, spec.Site, spec);
                        cip.IsActive = () => c.Display(view(spec)).PageSlot > 0;
                        cip.Mapped = (rf, id, down, action) => Current(c) ? mapped(c, id, down, action) : "superseded";
                    }
                    else
                    {
                        if (client.ReceiveBufferSize < 262144)
                            client.ReceiveBufferSize = 262144;
                        children = new Dictionary<int, PanelConnection>();
                        foreach (var member in c.Members)
                            children.Add(member.Rf, new PanelConnection(member, client) { Gateway = c });

                        cip = CipSession.ForGateway(n, note, c.Members);
                        cip.RemoteActive = rf => children[rf].Display(view(children[rf].Spec)).PageSlot > 0;
                        cip.RemoteUnavailable = (rf, slot) => ControlUnavailable != null &&
                            ControlUnavailable(children[rf].Spec, slot);
                        cip.Mapped = (rf, id, down, action) =>
                        {
                            PanelConnection handset;
                            if (Current(c) && children.TryGetValue(rf, out handset))
                                return mapped(handset, id, down, action);

                            return "superseded";
                        };
                    }
                    cip.Capture = panel => Capture?.Invoke(panel);
                    cip.Connect();
                    lock(gate){
                        if(stopped||!Same(pending,c))return;
                        pending.Remove(spec.Id);
                        PanelConnection old;
                        if(sessions.TryGetValue(spec.Id,out old))old.Client.Close();
                        sessions[spec.Id]=c;signons++;c.State=children == null ? "Starting" : "Ready";
                    }
                    note(spec.Prefix+" connected");
                    DateTime last=DateTime.UtcNow;string status=null;bool wasUnavailable=false;
                    while(Current(c)){
                        cip.SetFrame(weather());
                        if(client.Client.Poll(65000,SelectMode.SelectRead)){
                            cip.Read();last=DateTime.UtcNow;
                            if(c.State=="Starting"&&cip.Ready){
                                lock(gate){if(cip.Corrected)repairs++;c.State="Ready";}
                                note(spec.Prefix+" ready");
                            }
                        }
                        if((DateTime.UtcNow-last).TotalSeconds>100)throw new IOException("Panel silent");
                        if (children != null)
                        {
                            foreach (var handset in children.Values)
                            {
                                var next = handset.Display(view(handset.Spec));
                                bool warning = next.PageSlot > 0 && ControlUnavailable != null &&
                                    ControlUnavailable(handset.Spec, next.PageSlot.Value);
                                cip.UpdateRemote(handset.Spec.Rf, next,
                                    next != handset.LastView || warning != handset.LastWarning);
                                handset.LastView = next;
                                handset.LastWarning = warning;
                            }
                            continue;
                        }
                        if(!cip.RootReady)continue;
                        var v = c.Display(view(spec));
                        bool unavailable=v.PageSlot>0&&ControlUnavailable!=null&&ControlUnavailable(spec,v.PageSlot.Value);
                        cip.ControlUnavailable=unavailable;
                        cip.Update(v.Status,v.PageSlot>0,false,status!=v.Status||unavailable!=wasUnavailable,v.PageSlot);
                        wasUnavailable=unavailable;
                        status=v.Status;
                    }
                }
            }catch(Exception ex){
                lock(gate){
                    if(!Same(pending,c)&&!Same(sessions,c))return;
                    if(!(ex is EndOfStreamException))errors++;
                }
                note(spec.Prefix+" disconnected "+ex.GetType().Name);
            }finally{
                lock(gate){
                    if(Same(pending,c))pending.Remove(spec.Id);
                    if(Same(sessions,c))sessions.Remove(spec.Id);
                }
                client.Close();
                note(spec.Prefix+" closed");
            }
        }
        public void Dispose(){
            lock(gate){
                stopped=true;specs=new PanelSpec[0];
                if(listener!=null){listener.Stop();listener=null;}
                if(host!=null){host.Dispose();host=null;}
                Prune(pending);Prune(sessions);
            }
        }
    }
}
