using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime {
    // One reader and writer per connection. No UI or REST thread writes to this stream.

    internal sealed class CipSession {
        // The wire observer is only for workstation replays. SDK builds omit trace calls.
#if NET10_0_OR_GREATER
        internal Action<string> Observe { get; set; }
#endif
        internal Func<DateTime> UtcNow=()=>DateTime.UtcNow;
        OutputFrame previous;
        internal void SetFrame(OutputFrame frame){
            if (ConnectionTest || previous == frame) return;
            previous=frame;
            if(direct){
                gateway.Frame=frame==null ? null : new OutputFrame(spec.Map.Outputs,frame.Fields);
                return;
            }
            if (remotes != null)
            {
                foreach (var p in remotes)
                    endpoints[p.Rf].Frame = frame == null ? null : new OutputFrame(p.Map.Outputs, frame.Fields);
                return;
            }
        }
        private int gatewayId;
        private PanelSpec[] remotes;
        internal Func<int, bool> RemoteActive;
        internal Func<int, int, bool> RemoteUnavailable;

        internal static CipSession ForGateway(Stream stream, Action<string> log, PanelSpec[] peers)
        {
            var session = new CipSession(stream, log, peers[0].Site, null);
            session.gatewayId = peers[0].Id;
            session.remotes = peers;
            foreach (var p in peers)
            {
                Mapping.Check(p.Rf != 0 && p.Id == session.gatewayId && p.Address == peers[0].Address,
                    "Invalid gateway member");
                session.endpoints.Add(p.Rf, new Endpoint(session, p.Rf, p));
            }
            return session;
        }

        // Called between complete CIP frames, on the sole reader/writer.
        internal void Rebind(PanelSpec[] next)
        {
            if (direct)
            {
                gateway = gateway.Replace(null, next[0].Site);
                spec = next[0];
                site = spec.Site;
                previous = null;
                return;
            }

            foreach (var old in remotes)
                if (!Array.Exists(next, p => p.Rf == old.Rf))
                    endpoints.Remove(old.Rf);
            foreach (var p in next)
            {
                if (endpoints.TryGetValue(p.Rf, out var prior))
                {
                    if (prior.Matches(p)) continue;
                    endpoints[p.Rf] = prior.Replace(p);
                }
                else endpoints[p.Rf] = new Endpoint(this, p.Rf, p);
                if (previous != null)
                    endpoints[p.Rf].Frame = new OutputFrame(p.Map.Outputs, previous.Fields);
            }
            remotes = next;
        }

        internal void UpdateRemote(int rf, MediaView view, bool changed)
        {
            endpoints[rf].Update(view.Status, view.PageSlot > 0, false, changed, view.PageSlot);
        }
        [System.Diagnostics.Conditional("NET10_0_OR_GREATER")]
        private void Trace(string value)
        {
#if NET10_0_OR_GREATER
            Observe?.Invoke(value);
#endif
        }
        readonly Stream stream;
        internal const int Panel=-1;
        PanelSpec spec;
        bool ConnectionTest => spec != null && spec.ConnectionTest;
        bool Go {get{return spec!=null&&spec.Go;}}
        bool Touchpanel {get{return spec!=null&&spec.Touchpanel;}}
        internal bool RootReady {get{return (!Go&&!Touchpanel)||rootInit;}}
        internal bool Ready {get{return (Go||Touchpanel)?rootInit:panelData>=2;}}
        bool rootInit;
        readonly bool direct;
        // The TSR-310 has no number keys. Translate the four colour keys to
        // the standard handheld profile. Retain physical IDs for diagnostics.
        internal static string DirectInput(int level,int key,int widget){
            if(level==2&&key>=27)return key<=30 ? "K"+(key+12):"Unassigned"+key;
            if(level==1&&key>=401&&key<=410)return "K"+(key-374);
            if(level==1&&key==411)return "K38";
            return Mapping.Input(level,key,widget);
        }
        readonly Action<string> note;

        Endpoint gateway;
        readonly Dictionary<int,Endpoint> endpoints=new Dictionary<int,Endpoint>();
        Installation site;
        internal Func<int, string, bool, string, string> Mapped;
        internal Func<int, TileGrid, bool> GridSelected;
        internal Func<PanelSpec, InputHistory> Capture;
        internal bool ControlUnavailable;

        internal Func<bool> IsActive;
        internal CipSession(Stream stream,Action<string> note,Installation site,PanelSpec spec){
            this.spec=spec;
            bool panel=spec!=null;
            this.stream=stream;
            this.note=note;
            this.site=site;
            direct=panel;
            gateway=new Endpoint(this,panel?Panel:0);
        }
        // Only the owning session may build a turn. Drain in wire order before
        // taking another input or feedback turn. A slow peer cannot block others.
        readonly Queue<byte[]> output = new Queue<byte[]>();
        void Write(params byte[] frame) => output.Enqueue(frame);

        // Socket timeouts do not cover async I/O on the processor. Closing the
        // stream also interrupts outstanding Mono operations on expiry.
        void Expire() { try { stream.Dispose(); } catch (IOException) { } }
        internal async Task FlushAsync(){
            if(output.Count==0)return;
            using var deadline = new CancellationTokenSource();
            using var abort = deadline.Token.Register(Expire);
            while(output.Count!=0){
                var item=output.Dequeue();
                deadline.CancelAfter(2500);
                await stream.WriteAsync(item,0,item.Length,deadline.Token).ConfigureAwait(false);
            }
        }

        // The owner computes the earliest real expiry during each turn. A
        // completed read, notification or deadline starts the next turn.
        internal DateTime NextFeedback { get; private set; } = DateTime.MaxValue;
        internal void BeginFeedback() => NextFeedback=DateTime.MaxValue;
        internal void Schedule(DateTime due){
            if(due<NextFeedback)NextFeedback=due;
        }
        Task<int> first;
        internal async Task<bool> WaitForInputAsync(FeedbackSignal feedback, DateTime due){
            if(first==null) first=stream.ReadAsync(header,0,header.Length);
            var signal=feedback.Pending;
            if(!first.IsCompleted && !signal.IsCompleted){
                var delay=(int)Math.Min(int.MaxValue,Math.Ceiling((due-UtcNow()).TotalMilliseconds));
                if(delay>0){
                    using var expiry=new CancellationTokenSource();
                    var timeout=Task.Delay(delay,expiry.Token);
                    await Task.WhenAny(first,signal,timeout).ConfigureAwait(false);
                    if(!timeout.IsCompleted)expiry.Cancel();
                }
            }
            feedback.Consume();
            return first.IsCompleted;
        }
        internal async Task FinishAsync(){
            if(first==null)return;
            Expire();
            try { await first.ConfigureAwait(false); }
            catch(Exception ex) when(ex is IOException || ex is ObjectDisposedException ||
                                     ex is OperationCanceledException || ex is System.Net.Sockets.SocketException) {}
            first=null;
        }
        async Task ReceiveAsync(byte[] target,int start=0){
            for(int offset=start;offset<target.Length;){
                int n=await stream.ReadAsync(target,offset,target.Length-offset).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException();
                offset+=n;
            }
        }
        readonly byte[] header=new byte[3];
        // On the TSR-310, the first complete 05 after sign-on may be
        // followed by exactly three stray bytes. Never scan the stream for
        // possible commands. Validate the immediate alternative boundary.
        bool signedOn,checkBoundary;
        int panelData;
        internal bool Corrected {get;private set;}
        internal int DataFrames {get{return panelData;}}
        internal string PacketState="sign-on";
        static bool DataHeader(byte[] h){
            int size=(h[1]<<8)+h[2];
            return h[0]==5&&size>=4&&size<=2048;
        }
        static bool CompleteRecords(byte[] body){
            if(body.Length<4||body[0]!=0||body[1]!=0)return false;
            int pos=2;
            while(pos<body.Length){
                int size=body[pos];
                if(size==0||size>body.Length-pos-1)return false;
                pos+=size+1;
            }
            return true;
        }
        async Task<byte[]> AfterFirstDataAsync(byte op){
            // An ordinary heartbeat can also follow the first frame.
            if((op==13||op==14)&&header[1]==0&&(header[2]==0||header[2]==2)){
                var heartbeat=new byte[header[2]];await ReceiveAsync(heartbeat).ConfigureAwait(false);return heartbeat;
            }
            byte[] lead=new byte[3];await ReceiveAsync(lead).ConfigureAwait(false);
            if(DataHeader(header)&&lead[0]==0&&lead[1]==0){
                var clean=new byte[(header[1]<<8)+header[2]];
                Buffer.BlockCopy(lead,0,clean,0,3);await ReceiveAsync(clean,3).ConfigureAwait(false);
                if(!CompleteRecords(clean))throw new InvalidDataException("Panel startup record");
                return clean;
            }
            if(!DataHeader(lead))throw new InvalidDataException("Panel startup boundary");
            var body=new byte[(lead[1]<<8)+lead[2]];
            await ReceiveAsync(body).ConfigureAwait(false);
            if(!CompleteRecords(body))throw new InvalidDataException("Panel shifted record");
            header[0]=5;Corrected=true;
            return body;
        }
        async Task<byte[]> PacketAsync(){
            int count=0;
            if(first!=null){
                var ready=first;
                first=null;
                count=await ready.ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException();
            }
            using var deadline=new CancellationTokenSource(4500);
            using var abort=deadline.Token.Register(Expire);
            await ReceiveAsync(header,count).ConfigureAwait(false);
            byte op=header[0];
            int len=(header[1]<<8)+header[2];
            if(direct&&signedOn){
                if(checkBoundary){
                    checkBoundary=false;
                    PacketState="first boundary";
                    return await AfterFirstDataAsync(op).ConfigureAwait(false);
                }
                if(panelData<3)PacketState="data "+panelData;
            }
            if(len>2048)throw new InvalidDataException();
            var b=new byte[len];
            await ReceiveAsync(b).ConfigureAwait(false);
            return b;
        }
        internal async Task ConnectAsync(){
            Write(15,0,1,2);
            await FlushAsync().ConfigureAwait(false);
            var data=await PacketAsync().ConfigureAwait(false);
            byte op=header[0];
            if(direct){
                note(spec.Prefix+" sign-on "+op+" len "+data.Length+" id "+(data.Length>1?data[1].ToString("X2"):"?"));
                // TSW-760 3.002.1061 uses a 213-byte extended sign-on. Only
                // a provisioned touchpanel peer may use that form. Keep IP ID checks.
                bool classic=op==10&&data.Length==(Go?19:11);
                bool extended=Touchpanel&&op==0x26&&data.Length==213;
                if((!classic&&!extended)||data[1]!=spec.Id)throw new InvalidDataException("Unexpected panel sign-on");
                Write(2,0,4,0,0,0,3);
                await FlushAsync().ConfigureAwait(false);
                signedOn=true;return;
            }
            if(op!=10||data.Length!=11||data[1]!=gatewayId)throw new InvalidDataException("Expected gateway sign-on");
            Write(2,0,4,0,0,0,3);
            await FlushAsync().ConfigureAwait(false);
            note("Gateway signed on");
        }
        internal async Task ReadAsync(){
            var data=await PacketAsync().ConfigureAwait(false);
            byte op=header[0];
            if(op==13)Write(14,0,2,0,0);
            else if(op==5&&data.Length>=4){
                if(direct){
                    if(Go&&!CompleteRecords(data))throw new InvalidDataException("Bad Go frame");
                    if(++panelData==1&&!Go&&!Touchpanel&&signedOn&&CompleteRecords(data))checkBoundary=true;
                    gateway.PanelPacket(data);
                }
                else gateway.Parse(data,2,data.Length,0);
            }
            else if(op!=14)Trace("op"+op.ToString("X2")+"/"+data.Length);
            await FlushAsync().ConfigureAwait(false);
        }
        internal void Update(string status,bool active,bool showPrimary,bool changed,int? slot=null){
            if(direct){if(!RootReady || ConnectionTest)return;gateway.Update(status,active,showPrimary,changed,slot);return;}
        }
        // Only the gateway owns the socket. Each RF endpoint owns its own keypad
        // state, page pulse timer, refresh state and address for every reply.
        sealed class Endpoint {
            readonly CipSession owner;
            readonly int rf;
            readonly string prefix;
            Installation room;
            readonly PanelSpec remote;
            Mapping Map {get{return remote != null ? remote.Map : rf==Panel?owner.spec.Map:room.Map;}}
            bool HasFeedback {get{return remote != null || rf==Panel;}}
            bool mainRequested,welcomeRequested,showHeld;
            int reportedPage;
            TileGrid grid;
            private Tuple<string[], string[], Func<string, bool>> catalog;
            private int tilePage;
            private int AppCount => grid.Dynamic ? catalog?.Item1.Length ?? 0 : grid.Icons.Length;
            private int LastPage => Math.Max(0, AppCount - 1) / grid.Capacity;
            private DateTime acceptAppsAfter;
            // On RF handsets the wake touch can arrive before backlight feedback.
            // Require the matching release on the same, still-visible page.
            private string pendingApp;
            private DateTime appDeadline;

            // One recovery pass on the session writer after a retained RF grid wakes.
            private TileGrid wakeGrid;
            private int wakePage;
            private DateTime? wakeDue;
            private void DisplayEdge(bool lit, DateTime now)
            {
                if (remote == null) return;
                if (!lit)
                {
                    wakeGrid = grid != null && grid.SubpageCount > 0 && !controlsVisible && !opening ? grid : null;
                    wakePage = tilePage;
                    wakeDue = null;
                }
                else if (wakeGrid != null && !wakeDue.HasValue)
                    wakeDue = now.AddSeconds(6);
            }

            private void RecoverImages(DateTime now, bool currentGrid)
            {
                if (wakeGrid == null) return;
                if (grid != wakeGrid || tilePage != wakePage || controlsVisible || mainRequested)
                {
                    wakeGrid = null;
                    return;
                }
                if (!wakeDue.HasValue || now < wakeDue.Value) return;
                wakeGrid = null;
                if (!currentGrid || !awake || opening || pressedPage != 0 || tileUrls == null || tileVisibility == null) return;
                int first = grid.SubpageBase + 200 + (tilePage % grid.SubpageCount) * grid.Capacity;
                for (int join = first; join < first + grid.Capacity; ++join)
                {
                    if (!tileVisibility.TryGetValue(join, out var visible) || !visible ||
                        !tileUrls.TryGetValue(join, out var url) || string.IsNullOrEmpty(url) ||
                        url.EndsWith(ProjectHost.BlankPath, StringComparison.Ordinal)) continue;
                    Serial(1, join, url);
                }
            }

            private void TileValue(int join, string value)
            {
                if (join == 0 || tileUrls.TryGetValue(join, out var prior) && prior == value)
                    return;
                Serial(1, join, value);
                tileUrls[join] = value;
                requestedValues.Remove(join);
            }

            private static string TileText(string value)
            {
                var clean = MediaFeedback.Playback.Clean(value, 100)
                    .Replace('\u00a0', ' ').Replace('\u202f', ' ').Replace('\u2007', ' ')
                    .Replace('\u2019', '\'').Replace('\u2013', '-');
                return clean.Replace('<', '(').Replace('>', ')');
            }

            private string LaunchTile(int index)
            {
                if (catalog == null || index >= AppCount)
                    return "empty tile";
                if (owner.UtcNow() < acceptAppsAfter || owner.GridSelected?.Invoke(rf, grid) != true ||
                    !ReferenceEquals(grid.Catalog(), catalog))
                    return "stale tile";

                // Launch by ID, never by the position in a newer catalog. A failed
                // launch is not retried because an app may already have opened.
                try
                {
                    return catalog.Item3(catalog.Item1[index]) ? "app requested" : "app unavailable";
                }
                catch (Exception)
                {
                    return "app unavailable";
                }
            }

            private string Caption(string name)
            {
                string value = TileText(name);
                if (grid.LabelSize == 0)
                    return value;

                var text = new StringBuilder("<FONT face=\"Crestron Sans Pro\" size=\"" +
                    grid.LabelSize.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\" color=\"#F3FAFC\">");
                foreach (var c in value)
                {
                    string part = c == '&' ? "&amp;" : c.ToString();
                    if (text.Length + part.Length > 223)
                        break;
                    text.Append(part);
                }
                return text.Append("</FONT>").ToString();
            }

            // Background-loading panels can keep showing the prior bitmap until
            // a visibility edge. Defer that edge only for a changed, nonempty URL.
            private struct PendingReveal
            {
                internal DateTime Due;
                internal bool WaitForWrite;
            }
            private Dictionary<int, PendingReveal> loading;
            private DateTime nextReveal = DateTime.MaxValue;
            private DateTime visibilityAt = DateTime.MaxValue;
            private DateTime captionAt = DateTime.MaxValue;
            private int captionSlot;

            private DateTime nextPictureAddress;
            private bool ForegroundGrid => grid != null && grid.Dynamic && grid.ImageRevealMs == 0;

            // A join list names signals, not their contents. Coalesce requests
            // until the next update and always read the current page at that time.
            // An image object can keep its old bitmap while a new address
            // loads. On catalogue edits switch displaced apps to a hidden
            // object. Keep only the app IDs assigned to the panel's objects.
            private readonly Dictionary<int, string> pictureIds = new Dictionary<int, string>();
            private int[] foregroundLayers;
            private DateTime confirmVisibility = DateTime.MaxValue;

            private int SelectLayer(int i, string id, bool editing)
            {
                int layer = Math.Min(tilePage, grid.Layers - 1);
                if (grid.Layers < 2 || grid.ImageVisible == 0 || grid.Graphic == 0) return layer;
                int join = grid.Graphic + i + layer * grid.Capacity;
                int spare = layer == grid.Layers - 1 ? layer - 1 : grid.Layers - 1;
                int other = grid.Graphic + i + spare * grid.Capacity;
                if (pictureIds.TryGetValue(join, out var prior) && prior == id) return layer;
                if ((pictureIds.TryGetValue(other, out var saved) && saved == id) ||
                    (editing && tileVisibility.TryGetValue(grid.ImageVisible + i + layer * grid.Capacity, out var on) && on))
                {
                    layer = spare;
                    join = other;
                }
                pictureIds[join] = id;
                return layer;
            }

            private bool feedbackRequested;
            // Keep the completion records with the deferred join replies. Each
            // accepted list gets one, even if a group repeats the same join.
            private int gridListEnds;
            // Only join numbers are queued, so a delayed reply uses the latest binding.
            private readonly HashSet<int> requestedValues = new HashSet<int>();
            private readonly List<int> requestedVisibility = new List<int>();
            private void RequestGridFeedback() => feedbackRequested = true;

            // A full list can arrive before wake, before page selection or
            // between a catalogue event and its redraw. Queue numbers only.
            // Each grid answers its own joins after applying the latest list.
            private static bool GridJoin(TileGrid item, int join, bool digital)
            {
                if (item == null || item.SubpageCount == 0) return false;
                int offset = join - item.SubpageBase;
                int count = item.SubpageCount * item.Capacity;
                return digital && offset >= 0 && offset < item.SubpageCount ||
                    offset >= 100 && offset < 100+count || offset >= 200 && offset < 200+count;
            }
            private TileGrid GridForJoin(int join, bool digital)
            {
                if (Map.Grids != null)
                    foreach (var item in Map.Grids)
                        if (GridJoin(item,join,digital)) return item;
                return null;
            }
            private void AnswerGridRequests()
            {
                if (catalog == null) return;
                if (requestedValues.Count != 0)
                {
                    foreach (int join in requestedValues)
                        if (GridJoin(grid,join,false) && tileUrls.TryGetValue(join,out var value))
                            Serial(1,join,value);
                    requestedValues.RemoveWhere(j => GridJoin(grid,j,false));
                }
                if (requestedVisibility.Count == 0) return;
                // Use the same 32-bit batch limit as an ordinary join reply.
                var group = new List<byte>(66) { 0, 0 };
                void Flush()
                {
                    if (group.Count == 2) return;
                    group[0]=(byte)(group.Count-1);
                    Send(1,group.ToArray());
                    group.RemoveRange(2,group.Count-2);
                }
                foreach (int join in requestedVisibility)
                {
                    if (!GridJoin(grid,join,true) || !tileVisibility.TryGetValue(join,out bool visible)) continue;
                    if (group.Count==66) Flush();
                    int bit=join-1;
                    group.Add((byte)bit);
                    group.Add((byte)((bit>>8)|(visible?0:128)));
                }
                Flush();
                requestedVisibility.RemoveAll(j => GridJoin(grid,j,true));
            }

            private DateTime pictureRetryAt = DateTime.MaxValue;
            private int pictureRetry;
            private int ImageLayer(int tile) => Math.Min(tilePage, grid.Layers - 1);

            private void RepeatVisibility(bool picturesOnly = false)
            {
                int visibleMask = 0;
                var group = new List<byte>(66) { 0, 0 };
                void Flush()
                {
                    if (group.Count == 2) return;
                    group[0] = (byte)(group.Count - 1);
                    Send(1, group.ToArray());
                    group.RemoveRange(2, group.Count - 2);
                }
                void Repeat(int join)
                {
                    if (group.Count == 66) Flush();
                    int bit = join - 1;
                    group.Add((byte)bit);
                    bool on = tileVisibility.TryGetValue(join, out var shown) && shown;
                    int bitIndex = join - grid.ImageVisible;
                    if (on && bitIndex >= 0 && bitIndex < grid.Capacity * grid.Layers && bitIndex % grid.Capacity < 31)
                        visibleMask |= 1 << (bitIndex % grid.Capacity);
                    group.Add((byte)((bit >> 8) | (on ? 0 : 128)));
                }
                for (int i = 0; i < grid.Capacity; i++)
                {
                    if (picturesOnly)
                    {
                        int layer = ImageLayer(i);
                        int show = grid.ImageVisible + layer * grid.Capacity + i;
                        if (tileVisibility.TryGetValue(show, out bool visible) && visible)
                            Repeat(show);
                        continue;
                    }
                    Repeat(grid.Visible + i);
                    if (grid.ImageVisible > 0)
                        for (int k = 0; k < grid.Layers; k++)
                            Repeat(grid.ImageVisible + k * grid.Capacity + i);
                }
                bool sent = group.Count > 2;
                Flush();
                if (sent) grid.History?.Send(picturesOnly ? "highs=" : "mask=", visibleMask);
            }

            private void Picture(int offset, string url, bool visible, DateTime now)
            {
                int join = grid.Graphic + offset;
                bool changed = !tileUrls.TryGetValue(join, out var old) || old != url;
                bool live = grid.RokuIcons && grid.RokuPrepared != null;
                // An unresolved catalog is not a command to wipe retained pictures.
                // Only the RF transport spaces its serial writes.
                if (live && url.Length == 0)
                {
                    loading?.Remove(join);
                    if (grid.ImageVisible != 0) SetTileVisibility(grid.ImageVisible + offset, false);
                    else if (!visible && old != null) TileValue(join, "");
                    return;
                }
                if (remote != null && changed && url.Length != 0 && (live || grid.AppleStores != null))
                {
                    if (now < nextPictureAddress)
                    {
                        if (nextPictureAddress < nextReveal) nextReveal = nextPictureAddress;
                        return;
                    }
                    nextPictureAddress = now.AddMilliseconds(200);
                }
                if (grid.ImageVisible == 0)
                {
                    TileValue(join, url);
                    return;
                }

                int show = grid.ImageVisible + offset;
                if (live && !changed && grid.ImageVisible != 0 &&
                    (!tileVisibility.TryGetValue(show, out bool shown) || !shown) &&
                    (loading == null || !loading.ContainsKey(join)) && !grid.RokuPrepared(url))
                {
                    loading ??= new Dictionary<int, PendingReveal>();
                    loading[join] = new PendingReveal { Due = now, WaitForWrite = true };
                }
                if (grid.ImageRevealMs > 0 && changed)
                {
                    SetTileVisibility(show, false);
                    if (url.Length == 0)
                        loading?.Remove(join);
                    else
                    {
                        loading ??= new Dictionary<int, PendingReveal>();
                        loading[join] = new PendingReveal
                        {
                            Due = now.AddMilliseconds(grid.ImageRevealMs),
                            WaitForWrite = live
                        };
                    }
                }

                TileValue(join, url);
                if (loading != null && loading.TryGetValue(join, out var pending))
                {
                    var due = pending.Due;
                    // A TSW can paint the still-empty background when shown before
                    // its own HTTP response finishes. Poll only local completion
                    // state. Never resend the URL or block other tiles on one GET.
                    if (pending.WaitForWrite)
                    {
                        if (grid.RokuPrepared(url))
                        {
                            pending.WaitForWrite = false;
                            pending.Due = due = now.AddMilliseconds(Math.Min(350,grid.ImageRevealMs));
                            loading[join] = pending;
                        }
                        else
                        {
                            // The panel might still be in the FIFO, or may have
                            // satisfied the request from its own cache. Wait for
                            // a write or a bounded no-request fallback.
                            var limit = due.AddSeconds(12);
                            if (now < limit)
                            {
                                var check = now.AddMilliseconds(100);
                                due = check < limit ? check : limit;
                            }
                            else if (grid.RokuRequested?.Invoke(url) == true)
                                return; // No successful write. Keep the fallback name.
                        }
                    }
                    if (now < due)
                    {
                        if (due < nextReveal)
                            nextReveal = due;
                        return;
                    }
                    loading.Remove(join);
                    // The first RF burst and its full-layer correction can both
                    // be lost while the handset downloads a fresh page over Wi-Fi.
                    // Only freshly revealed Roku pictures start this short retry.
                    if (remote != null && grid.RokuIcons && visible && url.Length > 0)
                    {
                        pictureRetry = 0;
                        pictureRetryAt = now.AddSeconds(2);
                    }
                }
                SetTileVisibility(show, visible && url.Length > 0);
            }

            private int iconRevision;
            private bool tilesPending;
            private bool controlsVisible;

            private void SetTileVisibility(int join, bool visible)
            {
                if (join == 0 || tileVisibility.TryGetValue(join, out bool prior) && prior == visible)
                    return;

                int bit = join - 1;
                Send(1, 3, 0, (byte)bit, (byte)((bit >> 8) | (visible ? 0 : 128)));
                tileVisibility[join] = visible;
                requestedVisibility.Remove(join);
                if (grid.ImageVisible > 0 && join >= grid.ImageVisible && join < grid.ImageVisible + grid.Capacity * grid.Layers)
                    grid.History?.Send(visible ? "show" : "hide", join);
                // Artwork can become ready well after the page change.
                if (remote != null && grid.Dynamic && !tilesPending && !controlsVisible && !ForegroundGrid)
                    visibilityAt = owner.UtcNow().AddMilliseconds(400);
            }
            // These are the last join values for this endpoint, never image bytes.
            // Mapping reserves each graphic and visibility join for a single grid.
            private Dictionary<int, string> tileUrls;
            private Dictionary<int, bool> tileVisibility;

            // A gateway can re-initialize or request the full join list repeatedly
            // on the same socket. Neither means the VT Pro project was replaced.
            // New sessions and profile replacements start with a fresh Endpoint.
            private void RefreshTiles()
            {
                pendingApp = null;
                if (grid?.Dynamic == false || tileUrls == null)
                {
                    ResetTiles();
                    return;
                }
                if (remote == null || grid == null || controlsVisible || tilesPending || ForegroundGrid)
                    return;

                // Keep reveal deadlines and the current layer. Do not postpone
                // an outstanding repair or restart its caption cursor on each list.
                var due = owner.UtcNow().AddMilliseconds(400);
                if (visibilityAt > due) visibilityAt = due;
                if (captionAt == DateTime.MaxValue)
                {
                    captionAt = due;
                    captionSlot = 0;
                }
            }

            private void ResetTiles()
            {
                pendingApp = null;
                feedbackRequested = false;
                subStates.Clear();
                pictureIds.Clear();
                foregroundLayers = null;
                confirmVisibility = DateTime.MaxValue;
                tileUrls?.Clear();
                tileVisibility?.Clear();
                loading?.Clear();
                nextReveal = visibilityAt = captionAt = pictureRetryAt = DateTime.MaxValue;
                tilesPending = true;
            }

            // Repairs use the current joins only. No replay on ordinary full lists.
            private void ScheduleRadioRepair(DateTime now)
            {
                pictureRetryAt = DateTime.MaxValue;
                visibilityAt = controlsVisible ? DateTime.MaxValue : now.AddMilliseconds(400);
                captionAt = visibilityAt;
                captionSlot = 0;
            }

            private void RepairRadioPage(DateTime now)
            {
                // Reassert only active highs at 2, 7 and 18 s. Six pictures fit
                // in one 14-byte record. Never hide, reload or queue stale joins.
                if (now >= pictureRetryAt)
                {
                    RepeatVisibility(picturesOnly: true);
                    pictureRetry++;
                    pictureRetryAt = pictureRetry == 1 ? now.AddSeconds(5) :
                        pictureRetry == 2 ? now.AddSeconds(11) : DateTime.MaxValue;
                }
                if (now >= visibilityAt)
                {
                    visibilityAt = DateTime.MaxValue;
                    RepeatVisibility();
                }
                if (now >= captionAt)
                {
                    int count = Math.Min(grid.Capacity, AppCount - tilePage * grid.Capacity);
                    int join = grid.Label + captionSlot;
                    if (captionSlot < count && tileUrls.TryGetValue(join, out var text))
                        Serial(1, join, text);
                    captionSlot++;
                    captionAt = captionSlot < count ? now.AddMilliseconds(150) : DateTime.MaxValue;
                }
            }

            // Prime the same six caption slots and visibility mask on entry and
            // paging. The next feedback tick refreshes pictures from current URLs.
            // Do not emit a burst of per-layer off commands on first entry.
            private bool LiveRadioLayer => remote != null && grid != null && grid.Dynamic && grid.ImageRevealMs > 0 && grid.Graphic > 0 &&
                grid.ImageVisible > 0 && !controlsVisible &&
                (grid.RokuIcons && grid.LiveImage != null || grid.AppleStores != null);

            private sealed class SubState
            {
                internal string[] Ids, Names;
                internal int FirstIndex;
                internal readonly Dictionary<int, DateTime> AcceptAfter = new Dictionary<int, DateTime>();
                internal int Page = -1;
                // Pending slot numbers only. Always resolve against the current list.
                internal readonly HashSet<int> Promoted = new HashSet<int>();
                internal readonly HashSet<int> Pending = new HashSet<int>();
                internal readonly HashSet<int> Clear = new HashSet<int>();
                internal DateTime Due = DateTime.MaxValue;
            }
            private readonly Dictionary<TileGrid, SubState> subStates = new Dictionary<TileGrid, SubState>();
            private void WriteSubpageGrid(int size, Tuple<string[],string[],Func<string,bool>> apps, DateTime now)
            {
                // A temporarily unavailable feed carries no information about removals.
                // An actual zero-length catalogue still takes the ordinary clearing path.
                if (apps == null) return;
                int pages=grid.SubpageCount, start=grid.SubpageBase;
                if (!subStates.TryGetValue(grid, out var state)) subStates[grid]=state=new SubState();
                // Reuse the configured pages in groups when an installation
                // grows beyond the number of objects in the VT Pro-e project.
                int total=size*pages;
                int origin=(tilePage/pages)*total;
                int length=Math.Min(total,Math.Max(0,apps.Item1.Length-origin));
                bool rebuild=state.Ids==null || state.FirstIndex!=origin || length!=state.Ids.Length;
                if (!rebuild)
                    for(int j=0;j<length;j++)
                        if(apps.Item1[origin+j]!=state.Ids[j] || apps.Item2[origin+j]!=state.Names[j]) {rebuild=true; break;}
                var priorIds=state.Ids;
                if(rebuild)
                {
                    state.FirstIndex=origin;
                    state.Ids=new string[length];
                    state.Names=new string[length];
                    Array.Copy(apps.Item1,origin,state.Ids,0,length);
                    Array.Copy(apps.Item2,origin,state.Names,0,length);
                    grid.History?.Send("build",apps.Item1.Length);
                }
                var ids=state.Ids;
                var names=state.Names;
                int selected=controlsVisible ? -1 : tilePage % pages;
                int first=selected>=0 ? selected*size : 0;
                if(rebuild)
                {
                    for(int i=0;i<total;i++)
                    {
                        state.Pending.Add(i);
                        if(priorIds==null || i<priorIds.Length && (i>=ids.Length || ids[i]!=priorIds[i]))
                            state.Clear.Add(i);
                    }
                    state.Due=now.AddSeconds(2);
                }
                // Immediately promote the visible page and explicit join requests.
                // Other pages share the existing endpoint clock, one bank at a time.
                int background=-1;
                if(now>=state.Due)
                    for(int i=0;i<total;i++)
                        if(i/size!=selected && state.Pending.Contains(i)){background=i/size;break;}
                bool Ready(int i) => i/size==selected || i/size==background ||
                    state.Promoted.Contains(i);
                state.Promoted.Clear();
                if(requestedValues.Count!=0 || requestedVisibility.Count!=0)
                    for(int i=0;i<total;i++) if(
                    requestedValues.Contains(start+100+i) || requestedValues.Contains(start+200+i) ||
                    requestedVisibility.Contains(start+100+i) || requestedVisibility.Contains(start+200+i)) state.Promoted.Add(i);
                bool bindVisible=selected>=0 && (rebuild || state.Page!=selected);
                for(int i=0;i<total;i++)
                {
                    if(!state.Clear.Contains(i) || !Ready(i)) continue;
                    int image=start+200+i;
                    if(i>=ids.Length) SetTileVisibility(start+100+i,false);
                    SetTileVisibility(image,false);
                    TileValue(image,"http://"+room.Host+":"+ProjectHost.ICON_PORT+ProjectHost.BlankPath);
                }
                if(bindVisible)
                {
                    for(int i=first; i<first+size; i++)
                    {
                        bool occupied=i<ids.Length;
                        int text=start+100+i;
                        TileValue(text,occupied?Caption(names[i]):"");
                        SetTileVisibility(text,occupied);
                    }
                }
                if(state.Page!=selected || rebuild)
                {
                    for(int p=0;p<pages;p++) if(p!=selected) SetTileVisibility(start+p,false);
                    if(selected>=0) SetTileVisibility(start+selected,true);
                    state.Page=selected;
                    grid.History?.Send("select",selected+1);
                }
                for (int offset=0;offset<total;offset++)
                {
                    int i=(first+offset)%total;
                    bool visibleFirst=selected>=0 && offset<size;
                    int text=start+100+i, graphic=start+200+i;
                    bool occupied=i<ids.Length;
                    // Begin exactly the same lookups even while join delivery waits.
                    string url=occupied ? grid.IconFor(room.Host,ids[i]) ?? "" : "";
                    bool pending=state.Pending.Contains(i);
                    if(pending && !Ready(i)) continue;
                    bool replacing=state.Clear.Remove(i);
                    if(!occupied && !pending) continue;
                    if(pending)
                    {
                        state.Pending.Remove(i);
                        if(!visibleFirst)
                        {
                            TileValue(text,occupied?Caption(names[i]):"");
                            SetTileVisibility(text,occupied);
                        }
                    }
                    // Only a known, unchanged app can keep a previous URL while
                    // its resolver is temporarily unavailable.
                    if (url.Length != 0)
                    {
                        TileValue(graphic,url);
                        SetTileVisibility(graphic,true);
                    }
                    else if (!occupied || replacing ||
                        (grid.IconMissing?.Invoke(ids[i]) == true &&
                         (!tileUrls.TryGetValue(graphic,out var prior) || prior.Length==0)))
                        SetTileVisibility(graphic,false);
                    // Give the newly assigned object the same input guard as
                    // a page entry. Keep unrelated slots responsive.
                    if (replacing && occupied) state.AcceptAfter[i]=owner.UtcNow().AddMilliseconds(300);
                }
                if(state.Pending.Count==0)state.Due=DateTime.MaxValue;
                else
                {
                    if(background>=0)state.Due=now.AddSeconds(1);
                    if(state.Due<nextReveal)nextReveal=state.Due;
                }
            }
            // One synchronous page for both transports and both catalogues.
            // Use the same page on entry, paging and catalogue changes. Explicit
            // feedback requests also resend unchanged strings in the active bank.
            private void FillForeground(int count, int first, Tuple<string[],string[],Func<string,bool>> apps, bool full, DateTime now)
            {
                int used = controlsVisible ? 0 : Math.Min(count, Math.Max(0, AppCount - first));
                bool editing = foregroundLayers != null;
                if (foregroundLayers == null || foregroundLayers.Length != count)
                {
                    foregroundLayers = new int[count];
                    full = true;
                }
                if (full)
                {
                    for (int i = 0; i < count; i++)
                    {
                        int layer = i < used ? SelectLayer(i, apps.Item1[first + i], editing) : ImageLayer(i);
                        int old = foregroundLayers[i];
                        if (editing && grid.ImageVisible > 0 && (old != layer || i >= used) &&
                            tileVisibility.TryGetValue(grid.ImageVisible + old * count + i, out var shown) && shown)
                            confirmVisibility = now.AddSeconds(1);
                        foregroundLayers[i] = layer;
                        if (grid.ImageVisible > 0)
                            for (int k = 0; k < grid.Layers; k++)
                                if (k != layer || i >= used)
                                    SetTileVisibility(grid.ImageVisible + k * count + i, false);
                        int label = grid.Label + i;
                        if (feedbackRequested) tileUrls.Remove(label);
                        TileValue(label, i < used ? Caption(apps.Item2[first + i]) : "");
                        SetTileVisibility(grid.Visible + i, i < used);
                    }
                }
                if (grid.Graphic == 0 || controlsVisible) return;
                for (int i = 0; i < count; i++)
                {
                    int bank = foregroundLayers[i] * count;
                    int join = grid.Graphic + bank + i;
                    string url = i < used ? grid.IconFor(room.Host, apps.Item1[first + i]) ?? "" : "";
                    int show = grid.ImageVisible == 0 ? 0 : grid.ImageVisible + bank + i;
                    if (show != 0 && tileUrls.TryGetValue(join, out var prior) && prior != url)
                    {
                        SetTileVisibility(show, false);
                        if (url.Length == 0) confirmVisibility = now.AddSeconds(1);
                    }
                    if (feedbackRequested) tileUrls.Remove(join);
                    TileValue(join, url);
                    SetTileVisibility(show, url.Length != 0);
                }
                // One compact, current mask also repairs a dropped hide.
                // No saved page, delayed URL or recurring transmission.
                if (now >= confirmVisibility)
                {
                    confirmVisibility = DateTime.MaxValue;
                    RepeatVisibility();
                }
            }

            private void FillLegacyGrid(int count, int first, Tuple<string[],string[],Func<string,bool>> apps,
                bool redraw, DateTime now)
            {

                if (ForegroundGrid)
                {
                    FillForeground(count, first, apps, redraw || feedbackRequested, now);
                    feedbackRequested = false;
                    return;
                }
                bool pack = redraw && LiveRadioLayer;
                if (pack)
                {
                    nextReveal = now;
                    nextPictureAddress = now;
                }
                for (int i = 0; i < count; i++)
                {
                    int index = first + i;
                    bool visible = !controlsVisible && index < AppCount;
                    string url = "";
                    if (grid.Dynamic && !controlsVisible)
                    {
                        if (!pack) TileValue(grid.Label + i, visible ? Caption(apps.Item2[index]) : "");
                        if (grid.Graphic > 0 && visible)
                            url = grid.IconFor(room.Host, apps.Item1[index]);
                    }
                    else if (visible)
                        TileValue(grid.Graphic + i, grid.Url(room.Host, index));

                    int layer = ImageLayer(i);
                    int offset = layer * count + i;
                    if (redraw && grid.ImageVisible > 0)
                        for (int k = 0; k < grid.Layers; k++)
                        {
                            int show = grid.ImageVisible + k * count + i;
                            bool hide = k != layer || !visible;
                            if (pack)
                            {
                                if (hide || !tileVisibility.ContainsKey(show) ||
                                    !tileUrls.TryGetValue(grid.Graphic + offset, out var prior) || prior != url)
                                    tileVisibility[show] = false;
                            }
                            else if (hide) SetTileVisibility(show, false);
                        }
                    if (pack) tileVisibility[grid.Visible + i] = visible;
                    else
                    {
                        SetTileVisibility(grid.Visible + i, visible);
                        if (grid.Dynamic && !controlsVisible && grid.Graphic > 0)
                            Picture(offset, url, visible, now);
                    }
                }
                if (pack)
                {
                    // Retire displaced artwork before assigning the new captions.
                    RepeatVisibility();
                    for (int i = 0; i < count; i++)
                        TileValue(grid.Label + i, first + i < AppCount ? Caption(apps.Item2[first + i]) : "");
                }
            }

            private int observedGeneration;
            private bool opening;
            private void DrawTiles(int? slot, bool ready)
            {
                if (Map.Grids == null || !HasFeedback)
                    return;

                TileGrid selected = null;
                if (slot.HasValue)
                    foreach (var item in Map.Grids)
                        if (item.Slot == slot.Value)
                            selected = item;

                if (selected != grid)
                {

                    wakeGrid = null;
                    grid?.History?.Page(0);
                    // Page changes never invalidate outstanding HTTP writes.
                    pictureRetryAt = DateTime.MaxValue;
                    pendingApp = null;
                    foregroundLayers = null;
                    confirmVisibility = DateTime.MaxValue;
                    grid = selected;
                    opening = grid != null;
                    feedbackRequested = false;
                    controlsVisible = selected?.StartControls == true;
                    // Re-enter a retained layer with the same visibility edge as
                    // paging. Bindings and versioned addresses stay intact.
                    if (grid != null && grid.SubpageCount == 0 && tileVisibility != null && grid.ImageVisible > 0 && grid.ImageRevealMs > 0)
                        for (int i = 0; i < grid.Capacity; i++)
                        {
                            int show = grid.ImageVisible + i;
                            if (LiveRadioLayer) tileVisibility[show] = false;
                            else SetTileVisibility(show, false);
                        }
                    catalog = null;
                    tilePage = 0;
                    tilesPending = true;
                }

                if (grid == null || !ready || pressedPage != 0)
                    return;

                int generation = grid.Generation;
                bool signalled = opening || observedGeneration != generation;
                if (opening)
                {
                    opening = false;
                    grid.Opened?.Invoke();
                }
                observedGeneration = generation;
                if (grid.Dynamic && signalled)
                {
                    var current = grid.Catalog();
                    if (!ReferenceEquals(current, catalog))
                    {
                        catalog = current;
                        if (current!=null || grid.SubpageCount==0) tilePage = Math.Min(tilePage, LastPage);
                        tilesPending = true;
                    }
                }
                grid.History?.Page(controlsVisible ? 0 : tilePage + 1);
                int revision = signalled ? grid.IconRevision?.Invoke() ?? 0 : iconRevision;
                var now = owner.UtcNow();
                if (grid.SubpageCount == 0 && remote != null && grid.Dynamic && !ForegroundGrid)
                {
                    if (tilesPending)
                    {
                        ScheduleRadioRepair(now);
                    }
                    else
                    {
                        if (revision != iconRevision) pictureRetryAt = DateTime.MaxValue;
                        RepairRadioPage(now);
                    }
                }
                if (!tilesPending && !feedbackRequested && (controlsVisible || revision == iconRevision && now < nextReveal && now < confirmVisibility))
                    return;
                nextReveal = DateTime.MaxValue;
                bool redraw = tilesPending;
                if (redraw) pendingApp = null;
                iconRevision = revision;

                tileUrls ??= new Dictionary<int, string>();
                tileVisibility ??= new Dictionary<int, bool>();
                if (grid.SubpageCount > 0)
                {
                    WriteSubpageGrid(grid.Capacity, catalog, now);
                    // Do not schedule traffic for hidden pages. Retain
                    // pending slots for paging or an explicit request. Both still
                    // resolve through the same writer with current catalogue data.
                    if (subStates.TryGetValue(grid, out var bank) && bank.Due != DateTime.MaxValue)
                    {
                        if (nextReveal == bank.Due) nextReveal = DateTime.MaxValue;
                        bank.Due = DateTime.MaxValue;
                    }
                    // Changed bindings were sent by TileValue above. Honour explicit
                    // requests for unchanged values too, including the clearing PNG.
                    AnswerGridRequests();
                    feedbackRequested = false;
                }
                else FillLegacyGrid(grid.Capacity, tilePage * grid.Capacity, catalog, redraw, now);
                if (!redraw)
                    return;
                SetTileVisibility(grid.ControlsVisible, controlsVisible);
                SetTileVisibility(grid.AppsVisible, !controlsVisible);
                if (grid.Dynamic)
                {
                    TileValue(grid.PageLabel, catalog == null ? "Apps unavailable" :
                        AppCount == 0 ? "No apps" : (tilePage + 1) + " / " + (LastPage + 1));
                    acceptAppsAfter = owner.UtcNow().AddMilliseconds(300);
                }
                tilesPending = false;
                Note("Grid slot " + grid.Slot + " page " + (tilePage + 1) + " of " + (LastPage + 1));
            }

            private string Dispatch(string id, bool down, string action)
            {
                if (action == null)
                    return "unbound";
                if (owner.Mapped == null)
                    return "no handler";

                return owner.Mapped(rf, id, down, action);
            }

            private bool HandleTile(string id, bool down, out string outcome)
            {
                outcome = null;
                if (Map.Grids == null || !HasFeedback)
                    return false;

                if (grid != null && id == grid.Toggle)
                {
                    if (down)
                    {
                        pendingApp = null;
                        confirmVisibility = DateTime.MaxValue;
                        wakeGrid = null;
                        controlsVisible = !controlsVisible;
                        tilesPending = true;
                    }
                    outcome = "local view";
                    return true;
                }

                if (grid != null && !controlsVisible && (id == grid.Prev || id == grid.Next))
                {
                    if (down)
                    {
                        int page = Math.Max(0, Math.Min(LastPage, tilePage + (id == grid.Next ? 1 : -1)));
                        if (tilePage != page)
                        {
                            pendingApp = null;
                            foregroundLayers = null;
                            confirmVisibility = DateTime.MaxValue;
                            wakeGrid = null;
                            tilePage = page;
                            tilesPending = true;
                        }
                    }
                    outcome = "local page";
                    return true;
                }

                // The caption and artwork use one absolute press per app position.
                // Ignore hidden pages, old lists and any slot still being cleared.
                if (grid != null && grid.SubpageCount > 0 && id.Length > 1 && id[0] == 'D' &&
                    int.TryParse(id.Substring(1), out int press))
                {
                    int index = press - grid.SubpageBase - 300;
                    if (index >= 0 && index < grid.Capacity * grid.SubpageCount)
                    {
                        outcome = "inactive tile";
                        if (down && !controlsVisible && !tilesPending && (remote == null || awake) &&
                            subStates.TryGetValue(grid, out var state) && index / grid.Capacity == state.Page &&
                            (state.FirstIndex + index) / grid.Capacity == tilePage &&
                            (!state.AcceptAfter.TryGetValue(index, out var after) || owner.UtcNow() >= after) &&
                            index < state.Ids.Length && state.FirstIndex + index < AppCount &&
                            state.Ids[index] == catalog.Item1[state.FirstIndex + index])
                            outcome = LaunchTile(state.FirstIndex + index);
                        return true;
                    }
                }

                foreach (var item in Map.Grids)
                {
                    if (item.SubpageCount > 0 || !item.Matches(id))
                        continue;

                    outcome = down ? "inactive tile" : "unbound";
                    if (remote != null && item.Dynamic)
                    {
                        bool release = !down && pendingApp == id && owner.UtcNow() <= appDeadline;
                        pendingApp = null;
                        if (item != grid || controlsVisible || tilesPending || !awake) return true;
                        int tile = tilePage * grid.Capacity + int.Parse(id.Substring(1)) - item.Press;
                        if (release)
                            outcome = LaunchTile(tile);
                        else if (down && tile < AppCount && owner.UtcNow() >= acceptAppsAfter &&
                            owner.GridSelected?.Invoke(rf, grid) == true && ReferenceEquals(grid.Catalog(), catalog))
                        {
                            pendingApp = id;
                            appDeadline = owner.UtcNow().AddSeconds(2);
                            outcome = "tile pressed";
                        }
                        return true;
                    }
                    if (down && item == grid && !controlsVisible && !tilesPending)
                    {
                        int index = tilePage * grid.Capacity + int.Parse(id.Substring(1)) - item.Press;
                        if (item.Dynamic)
                        {
                            outcome = LaunchTile(index);
                            return true;
                        }
                        outcome = index < item.Icons.Length
                            ? Dispatch(id, true, "Tile." + (item.FirstEvent + index))
                            : "empty tile";
                    }
                    return true;
                }
                return false;
            }

            private string Deliver(string id, bool down, int level, DateTime now)
            {
                // Pair the release with its accepted press even across source changes.
                var check = owner.IsActive;
                bool active = down
                    ? (remote != null ? owner.RemoteActive(rf) : check != null && check())
                    : activeAtPress.Contains(id);
                if (down && active)
                    activeAtPress.Add(id);
                else
                    activeAtPress.Remove(id);

                string action = Map.Resolve(id, down, active);
                if (HandleTile(id, down, out var outcome))
                    return outcome;

                if (action == "Main")
                {
                    if (HasFeedback && HasPageFeedback() &&
                        (Map.HomeFollowsSource || level == 1 && down && reportedPage == 0))
                    {
                        // Let PanelConnection clear a local browse selection first.
                        // Update resolves the destination from the room's actual route.
                        mainRequested = false;
                        welcomeRequested = true;
                    }
                    else
                    {
                        welcomeRequested = false;
                        mainRequested = true;
                    }
                }
                if (down && action != null && (action == "SelectSource" || action.StartsWith("Route.", StringComparison.Ordinal)))
                {
                    localSlot = action == "SelectSource" ? 1 : int.Parse(action.Substring(6));
                    welcomeRequested = false;
                    localUntil = now.AddSeconds(6);
                    CancelFollow();
                }
                if (owner.remotes != null && remote == null)
                    return "gateway";

                return Dispatch(id, down, action);
            }

            // One outstanding destination per handset. A newer room state supersedes it.
            int? seenSlot;
            int pendingPage,pressedPage,localSlot;
            int awaitingPage,attempts,missedPage;
            DateTime confirmBy;
            const int MaxAttempts=3, ConfirmMs=1600;
            bool awake;
            DateTime wakeReady,localUntil;
            internal OutputFrame Frame;
            OutputFrame lastSent;
            bool replay=true;
            void Output(OutputMap o){Output(o,Frame);}
            OutputFrame lastPlayback;
            MediaFeedback.Playback sample;
            bool playbackReplay=true;
            PlaybackMap renderedPlayer;
            void PlayFeedback(int? slot,bool usable){
                if(rf==0||(!HasFeedback))return;
                if(!usable||!slot.HasValue){playbackReplay=true;return;}
                PlaybackMap map=Map.ForPlayer(slot.Value);
                if(renderedPlayer!=map){
                    if(renderedPlayer!=null){
                        var blank=renderedPlayer.Render(null);
                        foreach(var output in renderedPlayer.Outputs)Output(output,blank);
                    }
                    lastPlayback=null;sample=null;playbackReplay=true;renderedPlayer=map;
                }
                if(map==null)return;
                var feed=room.Playback;
                int remaining=0;
                var next=feed==null?null:feed.Read(map.Source,Environment.TickCount,out remaining);
                if(remaining>0)owner.Schedule(owner.UtcNow().AddMilliseconds(remaining));
                if(sample==next&&!playbackReplay)return;
                var frame=map.Render(next,room.Host);
                foreach(var o in map.Outputs)
                    if(playbackReplay||lastPlayback==null||lastPlayback.Values[o.Join]!=frame.Values[o.Join])Output(o,frame);
                sample=next;lastPlayback=frame;playbackReplay=false;
            }
            void Output(OutputMap o,OutputFrame payload){
                int j=o.Number-1;
                if(o.Kind=='A'){
                    int n=payload.Value(o.Join);
                    Send(1,5,20,(byte)(j>>8),(byte)j,(byte)(n>>8),(byte)n);
                }else if(o.Kind=='D'){
                    Send(1,3,0,(byte)j,(byte)((j>>8)|(payload.Value(o.Join)==0?128:0)));
                }else{
                    Serial(1,o.Number,payload.Values[o.Join]);
                }
            }
            internal Endpoint(CipSession owner,int rf, PanelSpec remote = null){
                this.remote = remote;
                this.owner=owner;this.rf=rf;room=remote != null ? remote.Site : owner.site;
                prefix=remote != null ? remote.Prefix+" " : rf==Panel?owner.spec.Prefix+" ":rf==0?"":"RF"+rf.ToString("X2")+" ";
            }
            [System.Diagnostics.Conditional("NET10_0_OR_GREATER")]
            private void Trace(string value) => owner.Trace(prefix + value);
            void Note(string value){owner.note(prefix+value);}
            internal bool Matches(PanelSpec p) => remote.Equivalent(p);
            // Retire old join caches, including pending page pulses, but keep
            // physical wake state. Never resolve a held key's up on the new map.
            private readonly Dictionary<string,string> priorKeys = new Dictionary<string,string>();
            internal Endpoint Replace(PanelSpec next, Installation directRoom = null)
            {
                if (pressedPage != 0) Page(false);
                var result = new Endpoint(owner, rf, next) {
                    room = directRoom ?? next.Site, awake = awake, wakeReady = wakeReady, lastChild = lastChild, refreshOnWake = true
                };
                foreach (var key in held)
                {
                    result.held[key.Key] = key.Value;
                    result.priorKeys[key.Key] = priorKeys.TryGetValue(key.Key, out var release)
                        ? release : Map.Resolve(key.Key, false, activeAtPress.Contains(key.Key));
                }
                return result;
            }
            internal void ResetKeys()
            {
                priorKeys.Clear();
                playbackReplay = replay = refreshOnWake = true;
                held.Clear();
                activeAtPress.Clear();
                repeatAfter.Clear();
                reportedPage = 0;
                RefreshTiles();
            }
            readonly Dictionary<string,DateTime> repeatAfter=new Dictionary<string,DateTime>();
            readonly Dictionary<string,DateTime> held=new Dictionary<string,DateTime>();
            readonly HashSet<string> activeAtPress=new HashSet<string>();
            DateTime lastChild=DateTime.MinValue, pageRelease=DateTime.MaxValue;
            bool refreshOnWake=true;
            static byte[] Wrap(int id,byte[] body){
                byte[] d=new byte[3+body.Length];
                d[0]=(byte)(d.Length-1);d[1]=32;d[2]=(byte)id;
                Buffer.BlockCopy(body,0,d,3,body.Length);return d;
            }
            void Send(int level,params byte[] msg){
                if(level==2)msg=Wrap(1,msg);
                if(level>0&&rf!=Panel)msg=Wrap(rf,msg);
                var frame=new byte[5+msg.Length];frame[0]=5;frame[1]=(byte)((frame.Length-3)>>8);frame[2]=(byte)(frame.Length-3);
                Buffer.BlockCopy(msg,0,frame,5,msg.Length);owner.output.Enqueue(frame);
            }
            void Selector(int join,int value){
                Send(1,11,56,0,0,(byte)(Map.SelectorId>>8),(byte)Map.SelectorId,
                    5,20,0,(byte)join,(byte)(value>>8),(byte)value);
            }
            bool warning, warningSent;
            void Display(string status,bool active){
                if(Map.ControlOfflineJoin>0){
                    int bit=Map.ControlOfflineJoin-1;
                    Send(1,3,0,(byte)bit,(byte)((bit>>8)|(warning?0:128)));
                    if(warningSent!=warning){
                        warningSent=warning;
                        Note("control feedback D"+Map.ControlOfflineJoin+(warning?" high":" low"));
                    }
                }
                if(Map.StatusJoin!=0){
                    string text=status.Length>48?status.Substring(0,48):status;
                    Serial(1,Map.StatusJoin,owner.Go?Label(text):text);
                }
                foreach(var source in Map.Sources){
                    if(source.FeedbackJoin==0)continue;
                    bool lit=active && (source.Slot==1?room.Source:source.Name)==status;
                    int j=source.FeedbackJoin-1;
                    Send(1,3,0,(byte)j,(byte)((j>>8)|(lit?0:128)));
                }
                if(Map.SelectorId!=0){
                    int item=active?Map.ItemFor(status):0;
                    Selector(item>0?1:0,0);Selector(item>0?0:1,item>0?item:Map.SelectedItem);
                }
                Note("Display "+status);
            }
            void Page(bool high){
                int index=pressedPage-1;
                Send(1,3,0,(byte)index,(byte)((index>>8)|(high?0:128)));
            }
            bool HasPageFeedback(){
                foreach(var source in Map.Sources)if(source.PageJoin!=0)return true;
                return false;
            }
            void CancelFollow(){
                awaitingPage=0;attempts=0;pendingPage=0;missedPage=0;
            }
            void PageInput(int level,int key,bool down){
                if(level==1){
                    if(!down&&reportedPage==key)reportedPage=0;
                    if(down){
                        if(key==Map.MainJoin)reportedPage=key;
                        foreach(var src in Map.Sources)if(src.PageJoin==key){reportedPage=key;playbackReplay=true;}
                    }
                }
                if(down && missedPage!=0 && (level>1 || key==missedPage ||
                    key==Map.MainJoin || Map.Resolve("D"+key,true,true)!=null))
                    CancelFollow();
                if(!down||(awaitingPage==0&&pendingPage==0))return;
                if(level==1){
                    if(key==awaitingPage||key==pendingPage){
                        Note("Confirmed page "+key+" attempts "+attempts);
                        CancelFollow();return;
                    }
                    // A late echo of the previous page must not cancel a newer route.
                    if(key==Map.MainJoin||key>=16000)return;
                    foreach(var source in Map.Sources)if(key==source.PageJoin)return;
                    if(Map.Resolve("D"+key,true,true)!=null)return;
                }else if(level!=3)return;
                // A local screen touch or selector takes priority over an automatic retry.
                if(attempts>0){Note("Page retry cancelled by local input");CancelFollow();}
            }
            void Follow(int slot,DateTime now){
                if((!HasFeedback))return;
                // The icon itself flips its local page. Leave that screen intact while
                // Home confirms it, including a poll that still shows the old route.
                if(localSlot!=0){
                    if(slot==localSlot){
                        seenSlot=slot;localSlot=0;pendingPage=Map.PageFor(slot);refreshOnWake=true;
                        if(pendingPage==reportedPage)pendingPage=0;
                        Note("Local slot "+slot);return;
                    }
                    if(now<localUntil&&(slot==seenSlot||slot==0))return;
                    localSlot=0;seenSlot=null;
                }
                if(seenSlot==slot)return;
                if (remote != null && slot > 0 && seenSlot == 0) mainRequested = false;
                CancelFollow();seenSlot=slot;
                pendingPage=Map.PageFor(slot);
                if(pendingPage==0)pendingPage=Map.MainJoin;
                refreshOnWake=true;
                Note("Follow slot "+slot+" page "+pendingPage);
            }
            internal void Update(string status,bool active,bool show,bool changed,int? slot){
                var now=owner.UtcNow();
                if(now>=pageRelease){Page(false);pressedPage=0;playbackReplay=true;replay=true;pageRelease=DateTime.MaxValue;refreshOnWake=true;}
                if(welcomeRequested){
                    // A Welcome page can outlive the last automatic follow or even
                    // its retry window. Re-evaluate this endpoint on the latest
                    // room snapshot, without issuing a source or power command.
                    welcomeRequested=false;
                    localSlot=0;CancelFollow();seenSlot=null;
                    int page=slot.HasValue?Map.PageFor(slot.Value):0;
                    if(page==0)mainRequested=true;
                    Note("Welcome destination "+(page==0?Map.MainJoin:page));
                }
                if(slot.HasValue)Follow(slot.Value,now);
                // A held Main indication is one pulse. Do not leave an old
                // Main pulse queued behind a source transition on an RF child.
                if (remote != null)
                {
                    if (show && !showHeld && pressedPage != Map.MainJoin) mainRequested = true;
                    showHeld = show;
                }
                else if (show) mainRequested = true;
                bool lit=awake&&now>=wakeReady;
                bool ready=lit&&(rf==Panel||(now-lastChild).TotalSeconds<45);
                if(mainRequested)CancelFollow();
                if(awaitingPage!=0&&now>=confirmBy&&pressedPage==0){
                    if(attempts>=MaxAttempts){
                        Note("Unconfirmed page "+awaitingPage+" after "+attempts+" attempts");
                        // Stop timed retries. Only new evidence from the panel
                        // can justify one final correction for this selection.
                        int missed=attempts==MaxAttempts ? awaitingPage : 0;
                        CancelFollow();
                        missedPage=missed;
                    }else if(ready&&slot.HasValue){
                        pendingPage=awaitingPage;
                        Note("Retry page "+pendingPage+" attempt "+(attempts+1));
                    }
                }
                // A quiet, lit handset can still receive a page. Send the first
                // edge once. Wait for fresh traffic before spending any retries.
                bool panelStandby=rf==Panel&&!awake&&lastChild!=DateTime.MinValue;
                bool pageReady=ready||(attempts==0 && (panelStandby || lit));
                if(pressedPage==0&&(mainRequested||(pageReady&&slot.HasValue&&pendingPage!=0))){
                    pressedPage=mainRequested?Map.MainJoin:pendingPage;
                    // Only automatic transitions on profiles with explicit page joins
                    // have a corresponding page-visible report. Never repeat a Home key.
                    if(!mainRequested&&pressedPage!=0&&HasPageFeedback()){
                        awaitingPage=pressedPage;attempts++;confirmBy=now.AddMilliseconds(ConfirmMs);
                    }
                    mainRequested=false;pendingPage=0;
                    if(pressedPage!=0){
                        Page(true);pageRelease=now.AddMilliseconds(200);
                        Note((pressedPage==Map.MainJoin?"Main ":"Page ")+pressedPage);
                    }
                }
                bool nextWarning=Map.ControlOfflineJoin>0&&active&&slot>0&&
                    (rf==Panel?owner.ControlUnavailable:remote != null ? owner.RemoteUnavailable != null && owner.RemoteUnavailable(rf, slot.Value) : false);
                if(nextWarning!=warning){warning=nextWarning;refreshOnWake=true;}
                if(changed)refreshOnWake=true;
                if(refreshOnWake&&pageRelease==DateTime.MaxValue&&((rf==Panel&&awake)||(now-lastChild).TotalSeconds<45)){
                    Display(status,active);refreshOnWake=false;
                }
                PlayFeedback(slot,awake&&now>=wakeReady&&pageRelease==DateTime.MaxValue&&
                    (ready||(slot.HasValue&&slot.Value>0&&reportedPage!=0&&reportedPage==Map.PageFor(slot.Value))));
                if(Frame!=null&&(replay||Frame!=lastSent)&&pageRelease==DateTime.MaxValue&&((rf==Panel&&awake)||(now-lastChild).TotalSeconds<45)){
                    int count=0;
                    foreach(var o in Map.Outputs){
                        if(!replay&&lastSent!=null&&lastSent.Values[o.Join]==Frame.Values[o.Join])continue;
                        Output(o);count++;
                    }
                    replay=false;lastSent=Frame;
                    if(count>0)Note("Feedback "+count+" joins");
                }
                // The current grid may still need a list or artwork update after
                // minutes of silence. This exception never initiates navigation.
                bool currentGrid = awake && now>=wakeReady && grid != null &&
                    grid.SubpageCount>0 && slot == grid.Slot && pendingPage == 0 &&
                    (awaitingPage == 0 || !opening) && !mainRequested;
                DrawTiles(slot, ready || panelStandby && awaitingPage == 0 || currentGrid);
                // DrawTiles cannot bind the new page until its existing
                // 200 ms pulse ends. Keep that list open through release.
                while (gridListEnds > 0 && pressedPage == 0)
                {
                    --gridListEnds;
                    Send(1,2,3,22);
                }
                RecoverImages(now, currentGrid);

                // Only re-arm work that can actually progress without another
                // incoming frame. Dormant handsets resume on their own traffic.
                owner.Schedule(pageRelease);
                if(awake && wakeReady>now)owner.Schedule(wakeReady);
                if(localSlot!=0 && localUntil>now)owner.Schedule(localUntil);
                if(awaitingPage!=0 && confirmBy>now)owner.Schedule(confirmBy);
                if(wakeGrid!=null && wakeDue.HasValue)owner.Schedule(wakeDue.Value);
                if(grid!=null && pressedPage==0 && !controlsVisible &&
                    (ready || panelStandby && awaitingPage==0 || currentGrid)){
                    owner.Schedule(nextReveal);
                    owner.Schedule(confirmVisibility);
                    if(grid.SubpageCount==0 && remote!=null && grid.Dynamic && !ForegroundGrid){
                        owner.Schedule(visibilityAt);
                        owner.Schedule(captionAt);
                        owner.Schedule(pictureRetryAt);
                    }
                }
            }
            // The AV4 sends a BCD local clock at gateway, panel and keypad initialization.
            static byte Bcd(int v){return (byte)((v/10)*16+v%10);}
            void Clock(int level){
                DateTime t=DateTime.UtcNow.AddMinutes(room.Minutes);
                Send(level,8,8,14,Bcd(t.Hour),Bcd(t.Minute),Bcd(t.Second),Bcd(t.Month),Bcd(t.Day),Bcd(t.Year%100));
            }
            // S1 in child slot 01 names the project. UI S1 is an independent root join.
            void Serial(int level,int number,string value){
                var bytes=Encoding.ASCII.GetBytes(value);
                if(bytes.Length>240)throw new InvalidDataException("Serial feedback too long");
                int j=number-1;
                byte[] packet=new byte[5+bytes.Length];
                packet[0]=(byte)(4+bytes.Length);packet[1]=21;
                packet[2]=(byte)(j>>8);packet[3]=(byte)j;packet[4]=3;
                Buffer.BlockCopy(bytes,0,packet,5,bytes.Length);Send(level,packet);
                var trace = grid?.History;
                if (trace != null && level == 1 && number >= grid.Graphic && number < grid.Graphic + grid.Capacity * grid.Layers)
                    trace.Address(number, value);
            }
            static string Label(string status){
                var label=new StringBuilder("<FONT face=\"Crestron Sans Pro\" size=\"32\" color=\"#64E4C2\">");
                foreach(char ch in status){
                    string fragment=ch=='&'?"&amp;":ch=='<'?"&lt;":ch=='>'?"&gt;":ch.ToString();
                    if(label.Length+fragment.Length>233)break;
                    label.Append(fragment);
                }
                return label.Append("</FONT>").ToString();
            }
            // Smart Graphics wall panels can request a full update with root 03 17
            // instead of the handheld startup sequence. Re-send current room state
            // and panel-specific outputs on every request, even with no room change.
            void PanelUpdate(bool init){
                if(init){ResetKeys();Send(1,2,3,0);}
                else if(subStates.Count>0)
                {
                    // A full-feedback request is not a change of app identity.
                    // Keep each bank and its pending clear deadlines. Resolve the
                    // values only after the latest catalogue has been applied.
                    pendingApp=null;
                    foreach(var item in subStates.Keys)
                    {
                        foreach(var join in tileUrls.Keys)
                            if(GridJoin(item,join,false)) requestedValues.Add(join);
                        foreach(var join in tileVisibility.Keys)
                            if(GridJoin(item,join,true) && !requestedVisibility.Contains(join))
                                requestedVisibility.Add(join);
                    }
                    RequestGridFeedback();
                    tilesPending=true;
                }
                else ResetTiles();
                Clock(1);Send(1,2,3,22);
                owner.rootInit=true;awake=true;wakeReady=owner.UtcNow();
                refreshOnWake=replay=true;
                if(init||pressedPage==0){
                    seenSlot=null;CancelFollow();localSlot=0;
                    welcomeRequested=mainRequested=false;
                }
                Note(init?"Panel initialized":"Panel requested feedback");
            }
            // Test feedback is private to one CIP connection.
            int testCount;
            bool testHeld;
            bool resetHeld;
            string testResult;

            void TestJoin(int join, bool down)
            {
                switch (join)
                {
                    case 0:
                        testHeld = false;
                        resetHeld = false;
                        testResult = testResult ?? "Home connected  /  0 tests";
                        break;
                    case 1:
                        if (down && !testHeld)
                        {
                            testCount++;
                            var local = owner.UtcNow().AddMinutes(room.Minutes);
                            testResult = "Home received  /  " + testCount + "  /  " +
                                local.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                        }
                        testHeld = down;
                        break;
                    case 2:
                        if (down && !resetHeld)
                        {
                            testCount = 0;
                            testResult = "Counter reset  /  0 tests";
                        }
                        resetHeld = down;
                        break;
                    default:
                        return;
                }
                Send(1, 3, 0, 0, (byte)(testHeld ? 0 : 128));
                Send(1, 3, 0, 1, (byte)(resetHeld ? 0 : 128));
                Send(1, 3, 0, 2, (byte)(testHeld ? 0 : 128));
                Serial(1, 1, Label(testResult));
            }

            void Initialize(int level){
                if(owner.Touchpanel&&level==1){PanelUpdate(true);return;}
                if(owner.Go){
                    // Initialize the slot and clock before sending its project name.
                    Send(level,2,3,0);Clock(level);
                    if(level==2){
                        owner.rootInit=false;
                        Serial(2,1,owner.spec.Project);
                    }else{
                        ResetKeys();owner.rootInit=true;awake=true;wakeReady=owner.UtcNow();
                        seenSlot=null;CancelFollow();localSlot=0;welcomeRequested=mainRequested=false;
                    }
                    Send(level,2,3,22);
                    if (level == 1 && owner.ConnectionTest) TestJoin(0, false);
                    return;
                }
                Trace("init"+level);
                Send(level,2,3,0);
                Clock(level);
                if(level==0)Send(0,3,3,39,1);
                if(level!=2)Send(level,2,3,22);
                if(level==1)PanelLists();
                ResetKeys();
                if(level==0)foreach(var e in owner.endpoints.Values)e.ResetKeys();
            }
            void PanelLists(){
                    if(owner.Go||owner.Touchpanel)return;
                    // Panel-specific startup list emitted by the reference TSR-302 definition.
                    // 0x19 lists use zero-based indices. D17230 (Backlight Off), D17547 (AC).
                    Send(1,8,3,0x19,0x73,0x9f,0x73,0xa0,0x73,0xa2);
                    Send(1,4,3,0x1a,0x81,0xaf);
                    Send(1,10,3,0x1b,0x81,0,0x81,0xaf,0x81,0xb0,0x81,0xb6);
                    Send(1,2,3,0x1c);
            }
            void JoinList(byte[] b,int at,int len){
                int digital=b[at+3],analog=b[at+4],serial=b[at+5];
                if(len!=6+2*(digital+analog+serial)){Trace("bad list counts");return;}
                int pos=at+6+2*(digital+analog);
                bool full=b[at+1]==0x22;
                // Join numbers are requests for feedback, not an echo of the
                // strings held on the panel. Never record payloads or URLs.
                bool requestsGrid = false, requestedName = false, requestedPicture = false;
                bool subpages = grid != null && grid.SubpageCount > 0;
                TileGrid requestedGrid=null;
                bool mixed=false, hasCaption=false, hasImage=false;
                bool mappedDigital = false;
                for (int i=0;i<digital+analog;i++)
                {
                    int j=at+6+2*i, id=b[j]*256+b[j+1];
                    if (id==0 || (i<digital && id>32768)) return;
                    if (i>=digital) continue;
                    if (GridForJoin(id,true)!=null) mappedDigital=true;
                }
                if (serial > 0)
                {
                    var request = new StringBuilder("serial-request ");
                    request.Append(owner.UtcNow().ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture))
                        .Append(full ? " full" : " page").Append(" 0x").Append(b[at+1].ToString("X2"))
                        .Append(" list=").Append(b[at+2]).Append(" bytes=").Append(len)
                        .Append(" d=").Append(digital).Append(" a=").Append(analog).Append(" s=").Append(serial);
                    if (grid != null) request.Append(" slot=").Append(grid.Slot).Append(" page=").Append(tilePage+1);
                    for (int i=0; i<serial; i++)
                    {
                        int number=256*b[pos+2*i]+b[pos+2*i+1];
                        request.Append(" S").Append(number);
                        var bank=GridForJoin(number,false);
                        if (bank!=null) requestedValues.Add(number);
                        if (subpages)
                        {
                            if (bank==null) continue;
                            if (requestedGrid!=null && requestedGrid!=bank) mixed=true;
                            requestedGrid=bank;
                            bool caption=number-bank.SubpageBase<200;
                            hasCaption |= caption;
                            hasImage |= !caption;
                            requestedName |= bank==grid && caption;
                            requestedPicture |= bank==grid && !caption;
                            continue;
                        }
                        if (!ForegroundGrid || controlsVisible) continue;
                        int offset = number - grid.Graphic;
                        int column = offset >= 0 ? offset % grid.Capacity : 0;
                        int layer = foregroundLayers == null ? ImageLayer(column) : foregroundLayers[column];
                        if (grid.Label>0 && number>=grid.Label && number<grid.Label+grid.Capacity) requestedName = true;
                        if (grid.Graphic > 0 && offset >= 0 && offset / grid.Capacity == layer) requestedPicture = true;
                    }
                    requestsGrid = requestedName || requestedPicture;
                    // A page-specific caption and image request identifies
                    // the visible grid. Full and mixed lists cannot do this.
                    if (!full && !mixed && hasCaption && hasImage &&
                        missedPage!=0 && missedPage==Map.PageFor(grid.Slot))
                    {
                        if (requestedGrid==grid) CancelFollow();
                        else
                        {
                            pendingPage=missedPage;
                            missedPage=0;
                            attempts=MaxAttempts; // final pulse, no more timed retries
                            Note("Wrong grid after missed page "+pendingPage);
                        }
                    }
                    // A matching page list confirms entry without another page
                    // pulse. A general refresh or unrelated list does not.
                    if (!full && requestedName && requestedPicture && awaitingPage != 0 &&
                        awaitingPage == Map.PageFor(grid.Slot))
                    {
                        reportedPage = awaitingPage;
                        CancelFollow();
                    }
                    if (requestsGrid)
                    {
                        for (int i=0; i<digital; i++)
                            request.Append(" D").Append(256*b[at+6+2*i]+b[at+7+2*i]);
                        RequestGridFeedback();
                    }
                    Note(request.ToString());
                }
                // Retain the existing length guard for unrelated lists.
                if (len>32 && !requestsGrid && !mappedDigital) return;
                Trace("list "+BitConverter.ToString(b,at,len));
                // Full (22) and page-change (23) lists contain one-based, big-endian join IDs.
                if(full){RefreshTiles();Clock(1);if(rf==Panel){awake=true;wakeReady=owner.UtcNow().AddMilliseconds(500);}}
                pos=at+6;
                for(int left=digital;left>0;left-=32){
                    int count=Math.Min(32,left);
                    byte[] d=new byte[2+2*count];
                    int used=2;
                    for(int i=0;i<count;i++,pos+=2){
                        int index=b[pos]*256+b[pos+1]-1;
                        if(index<0||index>32767)return;
                        if (GridForJoin(index+1,true)!=null)
                        {
                            if (!requestedVisibility.Contains(index+1)) requestedVisibility.Add(index+1);
                            if (GridJoin(grid,index+1,true)) RequestGridFeedback();
                            continue;
                        }
                        bool active=index==pressedPage-1;
                        if (tileVisibility != null && tileVisibility.TryGetValue(index + 1, out bool visible))
                            active = visible;
                        if(Frame!=null&&Frame.Value("D"+(index+1))==1)active=true;
                        d[used++]=(byte)index;
                        d[used++]=(byte)((index>>8)|(active?0:128));
                    }
                    if (used==2) continue;
                    if (used!=d.Length) Array.Resize(ref d,used);
                    d[0]=(byte)(used-1);
                    Send(1,d);
                }
                for(int left=analog;left>0;left-=16){
                    int count=Math.Min(16,left);
                    byte[] a=new byte[2+4*count];a[0]=(byte)(a.Length-1);a[1]=20;
                    for(int i=0;i<count;i++,pos+=2){
                        int index=b[pos]*256+b[pos+1]-1;
                        if(index<0)return;
                        a[2+4*i]=(byte)(index>>8);
                        a[3+4*i]=(byte)index;
                        if(Frame!=null){
                            int n=Frame.Value("A"+(index+1));
                            a[4+4*i]=(byte)(n>>8);a[5+4*i]=(byte)n;
                        }
                    }
                    Send(1,a);
                }
                // The reference omits unassigned serial values. Request the mapped header on wake.
                for(int i=0;i<serial;i++,pos+=2){
                    int join=256*b[pos]+b[pos+1];
                    if(Map.StatusJoin!=0&&join==Map.StatusJoin)refreshOnWake=true;
                    if(Frame!=null)foreach(var o in Map.Outputs)if(o.Kind=='S'&&o.Number==join)Output(o);
                }
                if(full)playbackReplay=true;
                if(Frame!=null&&full)replay=true;
                // Acknowledge the list after DrawTiles resolves queued joins
                // from the latest catalogue in the same session update.
                if (subpages && (requestsGrid || mappedDigital) && feedbackRequested)
                    ++gridListEnds;
                else
                    Send(1,2,3,22);
                if(full&&b[at+2]==5)PanelLists();
            }
            void ObjectRequest(byte[] b,int at){
                int objectId=256*b[at+6]+b[at+7];
                Trace("request "+objectId);
                if(objectId==0||(objectId!=Map.InactiveWidget&&objectId!=Map.SelectorId))return;
                byte hi=(byte)(objectId>>8),lo=(byte)objectId;
                if(b[at+1]==0x3d)Clock(1);
                if(objectId==Map.InactiveWidget){
                    // Original Pyng widget. Match the native unbound, inactive response.
                    Send(1,9,56,0,0,hi,lo,3,0,0,128);
                }else{
                    Send(1,23,56,0,0,hi,lo,17,20,0,0,0,0,0,1,0,0,0,2,0,0,0,5,0,0);
                    refreshOnWake=true;
                }
                Send(1,2,3,22);
            }
            // A 0x20 group carries repeated (child ID, record length, record) tuples.
            // Check the complete tuple boundary before visiting each child.
            void Children(byte[] b,int pos,int stop,int level){
                int records=0;
                while(pos<stop){
                    if(stop-pos<2){Trace("short group "+level);return;}
                    int id=b[pos++],size=b[pos],limit=pos+1+size;
                    if(size==0||limit>stop){Trace("bad child "+level+" id="+id+" n="+size+" left="+(stop-pos-1));return;}
                    Endpoint target;
                    if(level==0&&owner.endpoints.TryGetValue(id,out target)){
                        var now=owner.UtcNow();
                        if((now-target.lastChild).TotalSeconds>35)target.ResetKeys();
                        target.lastChild=now;
                        target.Trace("rx/"+size);
                        target.Parse(b,pos,limit,1);
                    }else if(level==1&&id==1){
                        Parse(b,pos,limit,2);
                    }else Trace("foreign "+level+" id="+id);
                    pos=limit;records++;
                }
                if(records>1)Trace("group"+level+" x"+records);
            }
            internal void PanelPacket(byte[] b){
                lastChild=owner.UtcNow();
                Parse(b,2,b.Length,1);
            }
            internal void Parse(byte[] b,int at,int end,int level,int widget=0){
                while(at<end){
                    int len=b[at++],next=at+len;
                    if(len==0||next>end){Trace("bad "+level+" len="+len+" left="+(end-at));return;}
                    int kind=b[at];
                    if(owner.Touchpanel&&!owner.rootInit&&!(level==1&&kind==3&&len==2&&(b[at+1]==0||b[at+1]==0x17))){
                        at=next;continue;
                    }
                    if(owner.Go){
                        bool init=kind==3&&len==2&&b[at+1]==0;
                        if ((level == 2 && !init) || (!owner.rootInit && kind != 32 && !init)) { at = next; continue; }
                    }
                    if (owner.ConnectionTest && level == 1 && kind != 32 && !(kind == 3 && len == 2 && b[at + 1] == 0))
                    {
                        if ((kind == 0 || kind == 39) && len == 3 && owner.rootInit)
                        {
                            int join = 1 + b[at + 1] + 256 * (b[at + 2] & 127);
                            TestJoin(join, (b[at + 2] & 128) == 0);
                        }
                        at = next;
                        continue;
                    }
                    if(kind==32&&len>=3&&level<2){

                        Children(b,at+1,next,level);
                    }else if(kind==56&&level==1&&len>=7&&b[at+1]==0&&b[at+2]==0){
                        int objectId=256*b[at+3]+b[at+4];
                        if(Map.Supports(objectId))Parse(b,at+5,next,3,objectId);
                        else Trace("unmapped widget "+objectId);
                    }else if((kind==39||kind==0)&&len==3&&level>0){
                        int key=1+b[at+1]+256*(b[at+2]&127);
                        bool down=(b[at+2]&128)==0;
                        if(level==1&&key==17230&&!down){playbackReplay=true;if(Frame!=null)replay=true;}
                        string id=rf==Panel&&!owner.Go&&!owner.Touchpanel?DirectInput(level,key,widget):Mapping.Input(level,key,widget);
                        DateTime prev,now=owner.UtcNow();
                        PageInput(level,key,down);
                        if(level==1&&(key==17229||key==17230)){
                            pendingApp = null;
                            bool lit=key==17229?down:!down;
                            if(lit&&!awake){wakeReady=now.AddMilliseconds(450);refreshOnWake=true;}
                            DisplayEdge(lit,now);
                            awake=lit;
                        }else if(down&&(level>1||key<16000))awake=true;
                        bool wasDown=held.TryGetValue(id,out prev);
                        if(down)held[id]=now;else held.Remove(id);
                        bool emit=down?(!wasDown||(!owner.Go&&(now-prev).TotalSeconds>2)):wasDown;
                        if (priorKeys.TryGetValue(id, out var oldRelease))
                        {
                            if (!down || emit) priorKeys.Remove(id);
                            if (!down)
                            {
                                if (oldRelease == "VolumeUpReleased" || oldRelease == "VolumeDownReleased")
                                    Dispatch(id, false, oldRelease);
                                at = next;
                                continue;
                            }
                            if (!emit) { at = next; continue; }
                        }
                        // Repeat only on a real RF hold report. No synthetic timer can
                        // continue raising volume after a dropped release or lost link.
                        if(Map.VolumeRepeat){
                            if(!down)repeatAfter.Remove(id);
                            else{
                                var a=Map.Resolve(id,true,true);
                                if(a=="VolumeUpPressed"||a=="VolumeDownPressed"){
                                    DateTime due;
                                    if(emit)repeatAfter[id]=now.AddMilliseconds(380);
                                    else if(repeatAfter.TryGetValue(id,out due)&&now>=due){
                                        emit=true;repeatAfter[id]=now.AddMilliseconds(320);
                                    }
                                }
                            }
                        }
                        Trace(id + (down ? "+" : "-") + (emit ? " pass" : down ? " repeat" : " orphan"));

                        var panel = remote ?? owner.spec;
                        var history = panel == null ? null : owner.Capture?.Invoke(panel);
                        if (history != null && !Map.TracksInput(id))
                            history = null;

                        if (!emit)
                        {
                            history?.Record(panel.Prefix, now, id, down, down ? "duplicate" : "orphan", null);
                        }
                        else
                        {
                            string outcome = "dispatch failed";
                            try
                            {
                                outcome = Deliver(id, down, level, now);
                            }
                            finally
                            {
                                if (history != null)
                                {
                                    string decision = !down || !wasDown ? "pass" :
                                        !owner.Go && (now - prev).TotalSeconds > 2 ? "stale hold" : "hold repeat";
                                    history.Record(panel.Prefix, now, id, down, decision, outcome);
                                }
                            }
                        }
                    }else if(owner.Touchpanel&&level==1&&kind==3&&len==2&&b[at+1]==0x17){
                        PanelUpdate(false);
                    }else if(kind==3&&len==2&&b[at+1]==0&&level<=2){
                        Initialize(level);
                    }else if(level==1&&kind==3&&len==8&&(b[at+1]==61||b[at+1]==62)&&b[at+2]==1&&b[at+3]==1&&b[at+4]==0&&b[at+5]==0){
                        ObjectRequest(b,at);
                    }else if(level==1 && kind==3 && len>=6 && (b[at+1]==0x22||b[at+1]==0x23) && (len%2)==0){
                        JoinList(b,at,len);
                    }else if(kind==20&&level==0&&len==5&&b[at+1]==7&&owner.endpoints.ContainsKey(b[at+2])){
                        Trace("link"+b[at+2]);
                    }else{
                        string tag="L"+level+" "+kind.ToString("X2")+"/"+len;
                        if(kind==32&&len>=2)tag+=" child="+b[at+1];
                        if(kind==56&&len>=5)tag+=" object="+(256*b[at+3]+b[at+4]);
                        if(kind==3&&len>=2)tag+=" sub="+b[at+1].ToString("X2");
                        Trace(tag);
                    }
                    at=next;
                }
            }
        }
    }
}
