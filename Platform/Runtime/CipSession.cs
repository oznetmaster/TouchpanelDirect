using System;
using System.Collections.Generic;
using System.Text;
using System.IO;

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
                gateway.Frame=frame==null||spec.Map==site.Map?frame:new OutputFrame(spec.Map.Outputs,frame.Fields);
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
        readonly PanelSpec spec;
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
        
        readonly Endpoint gateway;
        readonly Dictionary<int,Endpoint> endpoints=new Dictionary<int,Endpoint>();
        readonly Installation site;
        internal Func<int, string, bool, string, string> Mapped;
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
        void Write(params byte[] data){stream.Write(data,0,data.Length);}
        void Receive(byte[] target,int start=0){
            for(int offset=start;offset<target.Length;){
                int n=stream.Read(target,offset,target.Length-offset);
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
        byte[] AfterFirstData(ref byte op){
            // An ordinary heartbeat can also follow the first frame.
            if((op==13||op==14)&&header[1]==0&&(header[2]==0||header[2]==2)){
                var heartbeat=new byte[header[2]];Receive(heartbeat);return heartbeat;
            }
            byte[] lead=new byte[3];Receive(lead);
            if(DataHeader(header)&&lead[0]==0&&lead[1]==0){
                var clean=new byte[(header[1]<<8)+header[2]];
                Buffer.BlockCopy(lead,0,clean,0,3);Receive(clean,3);
                if(!CompleteRecords(clean))throw new InvalidDataException("Panel startup record");
                return clean;
            }
            if(!DataHeader(lead))throw new InvalidDataException("Panel startup boundary");
            var body=new byte[(lead[1]<<8)+lead[2]];
            Receive(body);
            if(!CompleteRecords(body))throw new InvalidDataException("Panel shifted record");
            op=5;Corrected=true;
            return body;
        }
        byte[] Packet(out byte op){
            Receive(header);
            op=header[0];
            int len=(header[1]<<8)+header[2];
            if(direct&&signedOn){
                if(checkBoundary){
                    checkBoundary=false;
                    PacketState="first boundary";
                    return AfterFirstData(ref op);
                }
                if(panelData<3)PacketState="data "+panelData;
            }
            if(len>2048)throw new InvalidDataException();
            var b=new byte[len];
            Receive(b);
            return b;
        }
        internal void Connect(){
            Write(15,0,1,2);
            byte op;var data=Packet(out op);
            if(direct){
                note(spec.Prefix+" sign-on "+op+" len "+data.Length+" id "+(data.Length>1?data[1].ToString("X2"):"?"));
                // TSW-760 3.002.1061 uses a 213-byte extended sign-on. Only
                // a provisioned touchpanel peer may use that form. Keep IP ID checks.
                bool classic=op==10&&data.Length==(Go?19:11);
                bool extended=Touchpanel&&op==0x26&&data.Length==213;
                if((!classic&&!extended)||data[1]!=spec.Id)throw new InvalidDataException("Unexpected panel sign-on");
                Write(2,0,4,0,0,0,3);signedOn=true;return;
            }
            if(op!=10||data.Length!=11||data[1]!=gatewayId)throw new InvalidDataException("Expected gateway sign-on");
            Write(2,0,4,0,0,0,3);
            note("Gateway signed on");
        }
        internal void Read(){
            byte op;var data=Packet(out op);
            if(op==13){Write(14,0,2,0,0);return;}
            if(op==5&&data.Length>=4){
                if(direct){
                    if(Go&&!CompleteRecords(data))throw new InvalidDataException("Bad Go frame");
                    if(++panelData==1&&!Go&&!Touchpanel&&signedOn&&CompleteRecords(data))checkBoundary=true;
                    gateway.PanelPacket(data);
                }
                else gateway.Parse(data,2,data.Length,0);
            }
            else if(op!=14)Trace("op"+op.ToString("X2")+"/"+data.Length);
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
            readonly Installation room;
            readonly PanelSpec remote;
            Mapping Map {get{return remote != null ? remote.Map : rf==Panel?owner.spec.Map:room.Map;}}
            bool HasFeedback {get{return remote != null || rf==Panel;}}
            bool mainRequested,welcomeRequested;
            int reportedPage;
            TileGrid grid;
            int tilePage,nextTile;
            DateTime nextTileAt;
            bool wasLit;
            void DrawTiles(DateTime now,int? slot,bool ready){
                if(Map.Grids==null||(!HasFeedback))return;
                TileGrid selected=null;
                if(slot.HasValue)foreach(var g in Map.Grids)if(g.Slot==slot.Value)selected=g;
                if(selected!=grid){grid=selected;tilePage=0;nextTile=0;}
                if(ready&&!wasLit)nextTile=0;
                wasLit=ready;
                if(!ready||grid==null||nextTile>=grid.Capacity||now<nextTileAt||pressedPage!=0)return;
                int i=nextTile++,index=tilePage*grid.Capacity+i;
                int vis=grid.Visible+i-1,graphic=grid.Graphic+i-1;
                if(index<grid.Icons.Length){
                    var url=Encoding.ASCII.GetBytes(grid.Url(room.Host,index));
                    var packet=new byte[url.Length+5];
                    packet[0]=(byte)(url.Length+4);packet[1]=21;packet[2]=(byte)(graphic>>8);packet[3]=(byte)graphic;packet[4]=3;
                    Buffer.BlockCopy(url,0,packet,5,url.Length);Send(1,packet);
                }
                Send(1,3,0,(byte)vis,(byte)((vis>>8)|(index>=grid.Icons.Length?128:0)));
                nextTileAt=now.AddMilliseconds(65);
                if(nextTile==grid.Capacity)Note("Grid slot "+grid.Slot+" page "+(tilePage+1)+" of "+(grid.Last+1));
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

                if (grid != null && (id == grid.Prev || id == grid.Next))
                {
                    if (down)
                    {
                        int page = Math.Max(0, Math.Min(grid.Last, tilePage + (id == grid.Next ? 1 : -1)));
                        if (tilePage != page)
                        {
                            tilePage = page;
                            nextTile = 0;
                        }
                    }
                    outcome = "local page";
                    return true;
                }

                foreach (var item in Map.Grids)
                {
                    if (!item.Matches(id))
                        continue;

                    outcome = down ? "inactive tile" : "unbound";
                    if (down && item == grid && nextTile == grid.Capacity)
                    {
                        int index = tilePage * grid.Capacity + int.Parse(id.Substring(1)) - item.Press;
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
                    if (level == 1 && down && reportedPage == 0 && HasPageFeedback() && HasFeedback)
                        welcomeRequested = true;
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
            int awaitingPage,attempts;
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
                var next=feed==null?null:feed.Read(map.Source,Environment.TickCount);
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
            internal void ResetKeys(){playbackReplay=true;replay=true;refreshOnWake=true;held.Clear();activeAtPress.Clear();repeatAfter.Clear();reportedPage=0;nextTile=0;}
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
                Buffer.BlockCopy(msg,0,frame,5,msg.Length);owner.Write(frame);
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
                awaitingPage=0;attempts=0;pendingPage=0;
            }
            void PageInput(int level,int key,bool down){
                if(level==1){
                    if(!down&&reportedPage==key)reportedPage=0;
                    if(down){
                        if(key==Map.MainJoin)reportedPage=key;
                        foreach(var src in Map.Sources)if(src.PageJoin==key){reportedPage=key;playbackReplay=true;}
                    }
                }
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
                if(show)mainRequested=true;
                bool ready=awake&&now>=wakeReady&&(rf==Panel||(now-lastChild).TotalSeconds<45);
                if(mainRequested)CancelFollow();
                if(awaitingPage!=0&&now>=confirmBy&&pressedPage==0){
                    if(attempts>=MaxAttempts){
                        Note("Unconfirmed page "+awaitingPage+" after "+attempts+" attempts");
                        CancelFollow();
                    }else if(ready&&slot.HasValue){
                        pendingPage=awaitingPage;
                        Note("Retry page "+pendingPage+" attempt "+(attempts+1));
                    }
                }
                // A connected Wi-Fi panel can accept page joins with its LCD off.
                // Keep RF and wake settling unchanged. Retries still wait for light.
                bool panelStandby=rf==Panel&&!awake&&lastChild!=DateTime.MinValue;
                bool pageReady=ready||(panelStandby&&attempts==0);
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
                DrawTiles(now,slot,ready||(panelStandby&&awaitingPage==0));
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
                Trace("list "+BitConverter.ToString(b,at,len));
                // Full (22) and page-change (23) lists contain one-based, big-endian join IDs.
                bool full=b[at+1]==0x22;
                if(full){Clock(1);if(rf==Panel){awake=true;wakeReady=owner.UtcNow().AddMilliseconds(500);}}
                int pos=at+6;
                if(digital>0){
                    byte[] d=new byte[2+2*digital];d[0]=(byte)(d.Length-1);
                    for(int i=0;i<digital;i++,pos+=2){
                        int index=b[pos]*256+b[pos+1]-1;
                        if(index<0||index>32767)return;
                        bool active=index==pressedPage-1;
                        if(Frame!=null&&Frame.Value("D"+(index+1))==1)active=true;
                        d[2+i*2]=(byte)index;
                        d[3+i*2]=(byte)((index>>8)|(active?0:128));
                    }
                    Send(1,d);
                }
                if(analog>0){
                    byte[] a=new byte[2+4*analog];a[0]=(byte)(a.Length-1);a[1]=20;
                    for(int i=0;i<analog;i++,pos+=2){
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
                            bool lit=key==17229?down:!down;
                            if(lit&&!awake){wakeReady=now.AddMilliseconds(450);refreshOnWake=true;}
                            awake=lit;
                        }else if(down&&(level>1||key<16000))awake=true;
                        bool wasDown=held.TryGetValue(id,out prev);
                        if(down)held[id]=now;else held.Remove(id);
                        bool emit=down?(!wasDown||(!owner.Go&&(now-prev).TotalSeconds>2)):wasDown;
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
                    }else if(level==1 && kind==3 && len>=6 && (b[at+1]==0x22||b[at+1]==0x23) && len<=32 && (len%2)==0){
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
