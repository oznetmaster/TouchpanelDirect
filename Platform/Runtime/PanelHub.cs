using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime {
    internal sealed class PanelConnection {
        internal volatile PanelSpec Spec;
        internal volatile PanelSpec[] Desired;
        internal void Rebind(PanelSpec next)
        {
            ClearSelection();
            LastView = null;
            LastWarning = false;
            Spec = next;
        }
        internal PanelConnection Gateway;
        internal PanelSpec[] Members;
        private MediaView LastView;
        private bool LastWarning;

        internal bool FeedbackChanged(MediaView next, bool warning)
        {
            // A provider can construct an equivalent snapshot on every update.
            // Explicit panel refreshes are handled separately by the CIP session.
            var previous = LastView;
            if (previous != null && previous.Status == next.Status &&
                previous.PageSlot == next.PageSlot && LastWarning == warning)
                return false;
            LastView = next;
            LastWarning = warning;
            return true;
        }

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
            if (action == "PowerOff" || action == "TogglePower")
            {
                // While a real source is still on, retain the local page until
                // Home confirms Off. Otherwise the old source flashes up first.
                if (selection == null || power == "PowerOff") return "PowerOff";
                ClearSelection();
                return "Main";
            }
            if (action == "Main" || action == "SelectSource")
                ClearSelection();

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
        internal readonly FeedbackSignal Feedback=new FeedbackSignal();
        internal readonly TcpClient Client;
        internal volatile string State="Signing on";
        internal PanelConnection(PanelSpec spec,TcpClient c){Spec=spec;Client=c;}
    }
    // Level-triggered notification. Only the session owner consumes it,
    // before reading the latest snapshots. Producers never touch the wire.
    internal sealed class FeedbackSignal {
        readonly object gate=new object();
        TaskCompletionSource<bool> pending=NewSignal();
        static TaskCompletionSource<bool> NewSignal() =>
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Pending { get { lock(gate)return pending.Task; } }
        internal void Notify(){lock(gate)pending.TrySetResult(true);}
        internal void Consume(){
            lock(gate)if(pending.Task.IsCompleted)pending=NewSignal();
        }
    }

    // Accept independently of the individual sign-ons and panel read loops.
    // Never call into Home or log while holding the registry lock.
    internal sealed class PanelHub : IDisposable {
        internal Func<DateTime> NoticeExpiry;
        internal void Changed(){
            lock(gate)foreach(var c in sessions.Values)c.Feedback.Notify();
        }
        internal void Changed(int id){
            lock(gate)if(sessions.TryGetValue(id,out var c))c.Feedback.Notify();
        }
        internal const int Port=49483;
        readonly object gate=new object();
        readonly Dictionary<int,PanelConnection> sessions=new Dictionary<int,PanelConnection>();
        readonly Dictionary<int,PanelConnection> pending=new Dictionary<int,PanelConnection>();
        internal Func<PanelSpec,int,bool> ControlUnavailable;
        internal Func<PanelSpec,int,int> GridSource;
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
        internal bool Current(PanelConnection c)
        {
            lock (gate)
            {
                var root = c.Gateway ?? c;
                if (stopped || !Same(sessions, root)) return false;
                if (c.Members != null) return true;
                var desired = root.Desired;
                return desired == null || Array.Exists(desired, c.Spec.Equivalent);
            }
        }
        void Prune(Dictionary<int,PanelConnection> table){
            foreach(var c in new List<PanelConnection>(table.Values)){
                var next = Array.FindAll(specs, p => p.Id == c.Spec.Id);
                if (next.Length > 0 && c.Spec.SameTransport(next[0]))
                {
                    // Publish the complete latest set, even on a fast A -> B -> A rollback.
                    // Only the socket worker changes live endpoints or writes CIP feedback.
                    c.Desired = next;
                    c.Feedback.Notify();
                    continue;
                }
                table.Remove(c.Spec.Id);c.Client.Close();restarts++;
            }
        }
        // Bind a newly requested Go port before publishing a new plan. A port
        // conflict must not disturb any existing clients or their feedback.
        internal void PrepareProjectHost(PanelSpec[] next)
        {
            lock (gate)
                if (!stopped && host == null && Array.Exists(next, p => p.Go))
                    host = new ProjectHost(next, note, bind, httpPort, identify);
        }
        internal void Configure(PanelSpec[] next){
            lock(gate){
                if(stopped)return;
                PrepareProjectHost(next);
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
                    _ = AcceptAsync(s);
                }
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
        async Task AcceptAsync(TcpListener s){
            while(true){
                TcpClient client=null;
                try{
                    client=await s.AcceptTcpClientAsync().ConfigureAwait(false);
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
                    _ = RunAsync(c);
                }catch(Exception){
                    if(client!=null)client.Close();
                    lock(gate)if(listener!=s)return;
                    await Task.Delay(150).ConfigureAwait(false);
                }
            }
        }
        async Task RunAsync(PanelConnection c){
            var spec=c.Spec;var client=c.Client;
            try{
                client.NoDelay=true;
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
                            if (children.TryGetValue(rf, out handset) && Current(handset))
                                return mapped(handset, id, down, action);

                            return "superseded";
                        };
                    }
                    cip.GridSelected = (rf, grid) =>
                    {
                        var target = children == null ? c : children[rf];
                        if (!Current(target) || target.Display(view(target.Spec)).PageSlot != grid.Slot)
                            return false;

                        var source = Array.Find(target.Spec.Map.Sources, item => item.Slot == grid.Slot);
                        return source != null && (source.ControlOnly || GridSource?.Invoke(target.Spec, grid.Slot) == grid.SourceId);
                    };
                    cip.Capture = panel => Capture?.Invoke(panel);
                    await cip.ConnectAsync().ConfigureAwait(false);
                    lock(gate){
                        if(stopped||!Same(pending,c))return;
                        pending.Remove(spec.Id);
                        PanelConnection old;
                        if(sessions.TryGetValue(spec.Id,out old))old.Client.Close();
                        sessions[spec.Id]=c;signons++;c.State=children == null ? "Starting" : "Ready";
                    }
                    note(spec.Prefix+" connected");
                    DateTime last=DateTime.UtcNow;
                    PanelSpec[] applied = null;
                    c.Feedback.Notify(); // Initial state, including changes during sign-on.
                    try{
                        while(true){
                            var deadline=last.AddSeconds(100);
                            if(cip.NextFeedback<deadline)deadline=cip.NextFeedback;
                            bool readable = await cip.WaitForInputAsync(c.Feedback,deadline).ConfigureAwait(false);
                            cip.BeginFeedback();
                            if(NoticeExpiry!=null)cip.Schedule(NoticeExpiry());
                            var nextProfiles = c.Desired;
                            if (nextProfiles != applied)
                            {
                                if (children == null)
                                {
                                    if (!spec.Equivalent(nextProfiles[0]))
                                    {
                                        cip.Rebind(nextProfiles);
                                        spec = nextProfiles[0];
                                        c.Rebind(spec);
                                    }
                                }
                                else
                                {
                                    cip.Rebind(nextProfiles);
                                    foreach (var old in c.Members)
                                        if (!Array.Exists(nextProfiles, p => p.Rf == old.Rf))
                                            children.Remove(old.Rf);
                                    foreach (var member in nextProfiles)
                                        if (!children.TryGetValue(member.Rf, out var child) || !child.Spec.Equivalent(member))
                                            children[member.Rf] = new PanelConnection(member, client) { Gateway = c };
                                    c.Members = nextProfiles;
                                    c.Spec = nextProfiles[0];
                                }
                                applied = nextProfiles;
                            }
                            lock (gate) if (stopped || !Same(sessions, c)) return;
                            cip.SetFrame(weather());
                            if(readable){
                                await cip.ReadAsync().ConfigureAwait(false);last=DateTime.UtcNow;
                                if(c.State=="Starting"&&cip.Ready){
                                    lock(gate){if(cip.Corrected)repairs++;c.State="Ready";}
                                    note(spec.Prefix+" ready");
                                }
                            }
                            if(DateTime.UtcNow>=last.AddSeconds(100))throw new IOException("Panel silent");
                            if (children != null)
                            {
                                foreach (var handset in children.Values)
                                {
                                    var next = handset.Display(view(handset.Spec));
                                    bool warning = next.PageSlot > 0 && ControlUnavailable != null &&
                                        ControlUnavailable(handset.Spec, next.PageSlot.Value);
                                    cip.UpdateRemote(handset.Spec.Rf, next,
                                        handset.FeedbackChanged(next,warning));
                                }
                                await cip.FlushAsync().ConfigureAwait(false);
                                continue;
                            }
                            if(!cip.RootReady)continue;
                            var v = c.Display(view(spec));
                            bool unavailable=v.PageSlot>0&&ControlUnavailable!=null&&ControlUnavailable(spec,v.PageSlot.Value);
                            cip.ControlUnavailable=unavailable;
                            cip.Update(v.Status,v.PageSlot>0,false,c.FeedbackChanged(v,unavailable),v.PageSlot);
                            await cip.FlushAsync().ConfigureAwait(false);
                        }
                    }finally{await cip.FinishAsync().ConfigureAwait(false);}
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
