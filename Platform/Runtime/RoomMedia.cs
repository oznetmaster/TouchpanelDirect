using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;


namespace TouchpanelDirect.Runtime
{
    // One per room. Access under RoomMedia.gate. A press can be repeated when
    // the same selector subpage reappears. An HTTP success can precede TV readiness.
    internal sealed class RoomRequests
    {
        private int? next;
        private int last, started, hold;
        private bool confirmed;
        internal bool Busy {get;private set;}
        internal bool HasNext {get{return next.HasValue;}}
        internal int Suppressed {get;private set;}
        internal string Toggle(string power) {return Busy ? (last>0?"PowerOff":"Inactive") : power;}

        // Positive Home source IDs, zero for Off. Only the latest unsent intent matters.
        internal bool Offer(int id, bool starting, int now)
        {
            if(last==id && (Busy || (id>0 && unchecked((uint)(now-started)) < hold))){
                if(id>0) Suppressed++;
                return false;
            }
            last=id;
            started=now;
            hold=starting?6500:1000;
            confirmed=false;
            next=id;
            Busy=true;
            return true;
        }
        internal string Take(){
            if(!next.HasValue)return null;
            int id=next.Value;
            next=null;
            return id==0?"power/off":"selectsource/"+id;
        }
        internal void Observe(bool off,bool on,int source){
            Busy=HasNext;
            if(Busy || last<=0)return;
            if(on && source==last)confirmed=true;
            else if(confirmed && (off || (on && source>0)))Reset();
        }
        internal void Reset(){
            next=null; last=0; hold=0; confirmed=false; Busy=false;
        }
    }

    internal sealed class RoomMedia : IDisposable
    {
        private readonly string BaseUri;
        internal readonly Installation Site;
        private volatile int sourceId;
        private volatile string lastError = "";
        private volatile int[] ids=new int[Mapping.MaxSources+1];
        private volatile int slot;
        private volatile bool switching;
        internal int ActiveSlot {get{return switching?0:slot;}}
        readonly MediaSelection selection=new MediaSelection();
        volatile int observedId;
        internal string Details { get { var a=ids;return "Media source "+sourceId+" slots "+a[1]+","+a[2]+","+a[3]+","+a[4]+" active "+ActiveSlot+" reported "+observedId+(selection.Retained?" retained":"")+" suppressed "+requests.Suppressed+" "+lastError; } }
        private readonly Action<string> display;
        internal Action SharedWake;
        private readonly object gate = new object();
        private readonly RoomRequests requests = new RoomRequests();
        private volatile bool stopped;
        private readonly StartupMute startupMute = new StartupMute();
        internal Func<int> Tick = () => Environment.TickCount;
        private string token, pin;
        private volatile MediaView view;
        internal int SourceFor(int slotIndex) {
            var snapshot=ids;
            return slotIndex>0 && slotIndex<snapshot.Length ? snapshot[slotIndex] : 0;
        }
        internal MediaView View {get{return view;}}
        internal bool Switching {get{return switching;}}
        private volatile string powerAction="Inactive";
        internal string PowerAction {get{lock(gate)return requests.Toggle(powerAction);}}
        internal bool SourceActive { get { return ActiveSlot!=0; } }
        internal string Status { get { return view.Status; } }

        internal bool UsesMedia { get; }

        // A custom button can operate a light even when Home has no media rooms.
        // Preserve media feedback for selectors, routing, players and active-only controls.
        internal static bool NeedsMedia(Mapping map)
        {
            bool Independent(string action) => action == null || action == "Main" ||
                action.StartsWith("Custom", StringComparison.Ordinal) ||
                action.StartsWith("Local.", StringComparison.Ordinal);

            return map.SelectorId != 0 || map.Sources.Length != 1 || map.Sources[0].Bank != 0 ||
                map.Sources[0].FeedbackJoin != 0 || map.Sources[0].PageJoin != 0 ||
                map.Grids?.Length > 0 || map.AllPlayers().Any() ||
                map.Bindings.Any(b => b.When == "Active" || !Independent(b.Press) || !Independent(b.Release));
        }

        internal RoomMedia(Installation site,string pin,string token,Action<string> display, bool usesMedia = true) {
            Site=site; BaseUri="https://"+site.Host+"/cws/api/";
            UsesMedia = usesMedia;
            view = usesMedia ? new MediaView(site.Room + " connecting", null)
                : new MediaView(site.Room + " ready", 0);
            this.pin=pin;this.token=token;this.display=display;
        }
        internal void Refresh() { lock (gate) { if (!stopped) Notify(); } }
        internal void SelectSource(int index=1) {
            int id=ids[index];
            if(id>0)Post(id);
        }
        internal void CancelMute()
        {
            lock (gate)
                startupMute.Reset();
        }

        internal string HoldMute(Mapping map, Func<bool> connected, Func<string> raiseEvent, Action<string> trace)
        {
            lock (gate)
            {
                if (stopped || startupMute.Target == 0)
                    return null;

                int targetSlot = Array.IndexOf(ids, startupMute.Target);
                if (targetSlot <= 0 || map.Route("Mute", targetSlot) != "Mute")
                    return null;

                var result = startupMute.Hold(connected, raiseEvent, trace, Tick());
                if (result == "startup Mute pending")
                    Notify();
                return result;
            }
        }

        internal void PowerOff() { Post(0); }
        private void Post(int id)
        {
            lock (gate) {
                if (stopped || sourceId==0) return;
                bool starting = powerAction != "PowerOff";
                int now = Tick();
                if (!requests.Offer(id, starting, now)) return;
                startupMute.Select(id, starting, now);
                switching=true;
                Notify();
            }
        }
        private void Update(string value, int? pageSlot)
        {
            if(view.Status==value&&view.PageSlot==pageSlot)return;
            view=new MediaView(value,pageSlot);
            display(value);
        }
        private void Notify()
        {
            if (SharedWake != null) SharedWake();
        }

        internal Source[] LastSources { get; private set; }

        internal string TakeCommand()
        {
            string command;
            lock (gate) command = requests.Take();
            if (command != null) selection.Clear();
            return command;
        }

        internal void CommandError(Exception error)
        {
            CancelMute();
            var web = error as WebException;
            if (web != null && web.Response != null) web.Response.Close();
            lastError = error.GetType().Name;
        }

        internal void Unavailable(Exception error)
        {
            if (stopped) return;
            CommandError(error);
            var reason = lastError;
            if (error is InvalidDataException) reason += " " + error.Message;
            selection.Clear();observedId=0;powerAction="Inactive";
            lastError=reason;
            lock(gate){ids=new int[Mapping.MaxSources+1];sourceId=0;slot=0;requests.Reset();switching=false;}
            Update("Home unavailable", null);
        }

        internal StartupMute.Intent ObserveRoom(Room room)
        {
            if (stopped)
                return null;
            bool off = string.Equals(room.currentPowerState, "off", StringComparison.OrdinalIgnoreCase);
            bool on = string.Equals(room.currentPowerState, "on", StringComparison.OrdinalIgnoreCase);
            int[] routes=new int[Mapping.MaxSources+1];
            string[] names=new string[routes.Length];
            foreach(var choice in Site.Map.Sources)names[choice.Slot]=choice.Slot==1?Site.Source:choice.Name;
            foreach (Source src in room.availableSources ?? new Source[0]) {
                for(int i=1;i<routes.Length;i++){
                    if(names[i]==null||!String.Equals(src.sourceName,names[i],StringComparison.OrdinalIgnoreCase))continue;
                    if(routes[i]!=0)throw new InvalidDataException("Ambiguous configured source");
                    routes[i]=src.id;
                }
            }
            if(routes[1]<=0)throw new InvalidDataException("Configured source unavailable");
            var priorView=view;
            bool routesChanged=!ids.SequenceEqual(routes);
            LastSources=room.availableSources;ids=routes;sourceId=routes[1];
            lastError="";
            observedId=room.currentSourceId ?? 0;
            int selected=selection.Resolve(Site.Map,routes,on,observedId);
            slot=selected;
            int? page=off?0:selected>0?selected:on&&observedId>0?-1:(int?)null;
            Update(off ? Site.Room+" Off" : selected>0 ? names[selected] : on ? Site.Room+" On" : Site.Room+" unknown", page);
            if(routesChanged && priorView==view)display(view.Status);
            StartupMute.Intent candidate = null;
            string outcome = null;
            lock (gate)
            {
                if (stopped)
                    return null;

                if (!requests.HasNext)
                    candidate = startupMute.Observe(on, off, observedId, room.currentMuteState, Tick(), out outcome);
                powerAction = MediaSelection.Power(on, off);
                requests.Observe(off, on, observedId);
                switching = requests.Busy;
                if (requests.HasNext)
                    Notify();
            }

            if (candidate == null || outcome == null)
                return candidate;

            candidate.Trace(outcome);
            return null;
        }

        internal int ClaimMute(StartupMute.Intent intent)
        {
            bool connected = intent.Connected();
            lock (gate)
                return stopped || requests.HasNext ? 0 : startupMute.Claim(intent, connected, Tick());
        }

        internal HttpWebRequest CreateRequest(string route, bool post, string key)
        {
            var request = (HttpWebRequest)WebRequest.Create(BaseUri + route);
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 4000;
            request.ServerCertificateValidationCallback = (s, cert, chain, errors) => {
                if (cert == null) return false;
                using (var hash = SHA256.Create()) {
                    string fingerprint = BitConverter.ToString(hash.ComputeHash(cert.GetRawCertData())).Replace("-", "");
                    return string.Equals(fingerprint, pin, StringComparison.OrdinalIgnoreCase);
                }
            };
            if (route == "login") request.Headers["Crestron-RestAPI-AuthToken"] = token;
            else request.Headers["Crestron-RestAPI-AuthKey"] = key;
            if (post) { request.Method = "POST"; request.ContentLength = 0; }
            return request;
        }
        public void Dispose() { lock (gate) { if (!stopped) { stopped = true; startupMute.Reset(); Notify(); } } }

        [DataContract] internal sealed class LoginResult {
            [DataMember] public string AuthKey { get; set; }
            [DataMember] public string authKey { get; set; }
            [DataMember] public string authkey { get; set; }
        }
        [DataContract] internal sealed class Result { [DataMember] public string status; }
        [DataContract] internal sealed class Rooms { [DataMember] public Room[] mediaRooms; }
        [DataContract] internal sealed class Source { [DataMember] public int id; [DataMember] public string sourceName; }
        [DataContract] internal sealed class Room {
            [DataMember] public Source[] availableSources;
            [DataMember] public int id;
            [DataMember] public string currentPowerState;
            [DataMember] public string currentMuteState;
            [DataMember] public int? currentSourceId;
        }
    }
}
