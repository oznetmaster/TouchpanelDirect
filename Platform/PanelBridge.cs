// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Threading;
using TouchpanelDirect.Runtime;

namespace TouchpanelDirect
{
    // One listener per platform. All panels in a location share its media state.
    [DataContract] internal sealed class PanelPlan
    {
        [DataMember(IsRequired=true)] public string Host, Certificate;
        [DataMember] public double? Latitude, Longitude;
        [DataMember] public int UtcMinutes;
        [DataMember(IsRequired=true)] public PanelRoom[] Rooms;
    }
    [DataContract] internal sealed class PanelRoom
    {
        [DataMember(IsRequired=true)] public int Location;
        [DataMember(IsRequired=true)] public string Label, Source, Panels;
    }

    internal sealed class PanelBridge : IDisposable
    {
        readonly Dictionary<int,RoomMedia> media=new Dictionary<int,RoomMedia>();
        readonly PanelSpec[] panels;
        readonly PanelHub hub;
        readonly IPAddress listenAddress;
        private MediaCoordinator coordinator;
        readonly Action<string> status;
        readonly string token, key, json;
        readonly Dictionary<int,Room> owners=new Dictionary<int,Room>();
        volatile OutputFrame frame;
        volatile bool stopped;
        readonly ControlNotices notices = new ControlNotices();
        bool signals;
        WeatherFeed weather;
        PlaybackFeed playback;
        ProjectHost icons;
        string services = "";

        private volatile bool diagnostics;
        internal Action<string> DebugLog;
        volatile string last="", forecast="";
        readonly object healthGate=new object();
        readonly Dictionary<string,string> handshake=new Dictionary<string,string>();
        readonly Dictionary<string,string> readyAt=new Dictionary<string,string>();
        readonly Dictionary<string,string> warningEdge=new Dictionary<string,string>();
        readonly Dictionary<string,string> failure=new Dictionary<string,string>();
        static string Stamp()=>DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)+"Z";
        string Diagnostics(){
            lock(healthGate){
                var parts=new List<string>();
                foreach(var p in panels){
                    var id=p.Prefix;
                    string sign,ok,err,edge;
                    warningEdge.TryGetValue(id,out edge);
                    handshake.TryGetValue(id,out sign);readyAt.TryGetValue(id,out ok);failure.TryGetValue(id,out err);
                    parts.Add(id+" "+p.Address+" room "+p.Site.RoomId+" hello "+(sign??"never")+" ready "+(ok??"never")+" last error "+(err??"none")+(edge==null?"":" last warning "+edge));
                }
                return String.Join(" | ",parts);
            }
        }
        internal bool Same(string config,string web,string weatherKey) =>
            json==config && token==web && key==weatherKey;
        internal PanelBridge(string config,string web,string weatherKey,RoomMap[] maps,Action<string> publish)
        {
            status=publish;json=config;token=web;key=weatherKey;
            var plan=Mapping.Decode<PanelPlan>(config);
            Mapping.Check(!String.IsNullOrWhiteSpace(token)&&plan.Certificate.Length==64&&
                plan.Certificate.All(Uri.IsHexDigit),"Check Home API settings");
            Mapping.Check(plan.UtcMinutes>=-720&&plan.UtcMinutes<=840,"UTC minutes");
            bool local = IPAddress.IsLoopback(IPAddress.Parse(Installation.Address(plan.Host)));
            listenAddress = local ? IPAddress.Loopback : IPAddress.Any;
            var all=new List<PanelSpec>();
            foreach(var room in plan.Rooms)
            {
                Mapping.Check(maps.Any(m=>m.Location==room.Location)&&!media.ContainsKey(room.Location),"Unknown or duplicate room");
                var site=new Installation(plan.Host,room.Location,room.Label,room.Source,plan.UtcMinutes,
                    plan.Latitude,plan.Longitude,PanelSpec.FirstProfile(room.Panels));
                var specs=PanelSpec.LoadPlatform(site,room.Panels);
                Mapping.Check(specs.Length>0&&specs.All(p=>p.Site==site && IPAddress.IsLoopback(IPAddress.Parse(p.Address)) == local),"Expected local panels");
                all.AddRange(specs);
                bool usesMedia = specs.Any(p => RoomMedia.NeedsMedia(p.Map));
                media.Add(room.Location, new RoomMedia(site, plan.Certificate, token, _ => Publish(), usesMedia));
            }
            panels=all.ToArray();
            Mapping.Check(panels.Length > 0, "Empty panel list");
            PanelSpec.ValidatePlatform(panels);
            hub=new PanelHub(Note,p=>media[p.Site.RoomId].View,()=>frame,Button,
                listenAddress,PanelHub.Port,ProjectHost.Port);
        }
        internal IEnumerable<string> Controls(RoomMap map, string mode)
        {
            foreach (var panel in panels.Where(p => p.Room == map.Location))
            {
                if (mode != RoomMap.BASIC)
                    foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                        for (int i = 0; i < grid.Icons.Length; i++)
                            yield return RoomMap.AppEvent(grid.FirstEvent + i);

                var actions = panel.Map.Bindings.SelectMany(b => new[] { b.Press, b.Release })
                    .Where(a => a != null && a != "TogglePower").Distinct(StringComparer.Ordinal).ToArray();
                foreach (var source in panel.Map.Sources)
                {
                    foreach (var original in actions)
                    {
                        var action = source.Controls?.FirstOrDefault(a => a.Action == original)?.Target ?? original;
                        var name = RoomMap.ControlName(mode, source.Bank, action);
                        if (name.Length != 0)
                            yield return name;
                    }
                }
            }
        }

        internal void Start(IEnumerable<Room> children)
        {
            foreach(var child in children) owners.Add(child.Map.Location,child);
            var routedRooms = media.Values.Where(room => room.UsesMedia).ToArray();
            signals = routedRooms.Length == 0 || notices.Start();
            var names = panels.SelectMany(p => p.Map.AllPlayers()).Select(m => m.Source)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names.Length > 0)
            {
                try
                {
                    playback = new PlaybackFeed(names, Note);
                    foreach (var panel in panels) panel.Site.Playback = playback;
                    services += " | Playback sources " + names.Length;
                }
                catch (System.Net.Sockets.SocketException) { services += " | Playback port unavailable"; }
            }
            if (panels.Any(p => p.Map.Grids?.Length > 0))
            {
                try
                {
                    icons = new ProjectHost(panels, Note, listenAddress, ProjectHost.ICON_PORT,
                        ep => ep.Address.ToString(), true);
                    services += " | App icons enabled";
                }
                catch (System.Net.Sockets.SocketException) { services += " | Icon port unavailable"; }
            }
            if (panels.Any(p => p.Go && !ProjectHost.Available(p.Project)))
                services += " | Go files missing at startup";
            hub.ControlUnavailable=(spec,slot)=>notices.Offline(media[spec.Site.RoomId].SourceFor(slot),DateTime.UtcNow);
            hub.Configure(panels);
            if (routedRooms.Length > 0)
            {
                coordinator = new MediaCoordinator(routedRooms);
                coordinator.Start();
            }
            var wx=panels.FirstOrDefault(p=>p.Map.Outputs.Any(o=>o.Field.StartsWith("Weather.",StringComparison.Ordinal)));
            if(wx!=null){
                weather=new WeatherFeed(wx.Site,(s,f)=>{forecast=s;frame=f;Publish();});
                weather.Start(key);
            }
            Publish();
        }
        internal void SetDiagnostics(bool enabled)
        {
            if (diagnostics == enabled || stopped)
                return;

            lock (healthGate)
            {
                diagnostics = enabled;
                last = "";
                handshake.Clear();
                readyAt.Clear();
                failure.Clear();
                warningEdge.Clear();
            }
            foreach (var room in owners.Values)
                room.SetDiagnostics(enabled);

            hub.Capture = enabled ? Capture : null;
            Publish();
        }

        private InputHistory Capture(PanelSpec panel) =>
            !stopped && diagnostics ? owners[panel.Room].Capture : null;

        void Note(string msg){
            if(!(msg.Contains(" connected")||msg.Contains(" disconnected")||msg.Contains(" sign-on ")||
                msg.Contains(" control feedback D")||msg.EndsWith(" ready")||msg.EndsWith(" closed")))return;
            if (!diagnostics)
            {
                if (msg.Contains(" connected") || msg.EndsWith(" ready") || msg.EndsWith(" closed"))
                    Publish();
                return;
            }

            var id=msg.Split(' ')[0];
            lock(healthGate){
                if (!diagnostics)
                    return;
                if(msg.Contains(" sign-on "))handshake[id]=msg.Substring(id.Length+1);
                if(msg.EndsWith(" ready")){readyAt[id]=Stamp();warningEdge.Remove(id);}
                if(msg.Contains(" control feedback D"))warningEdge[id]=msg.Substring(msg.IndexOf(" feedback D")+10)+" "+Stamp();
                if(msg.Contains(" disconnected"))failure[id]=Stamp()+" "+msg.Substring(id.Length+1);
            }
            if (diagnostics && (msg.EndsWith(" ready") || msg.Contains(" disconnected") || msg.EndsWith(" connected"))
                && panels.Any(p => p.Prefix == id))
            {
                string state = msg.EndsWith(" ready") ? " ready" :
                    msg.EndsWith(" connected") ? " connected" : " disconnected";
                DebugLog?.Invoke(id + state);
            }
            Publish();
        }
        void Publish(){
            if(stopped)return;
            status(hub.Summary()+(signals?" | ":" | Control notices unavailable | ")+string.Join(", ",media.Values.Select(m=>m.Status+(notices.Offline(m.SourceFor(m.ActiveSlot),DateTime.UtcNow)?" controls offline":"")))+" | "+forecast+(diagnostics ? " | "+last+" | "+Diagnostics() : "")+services);
        }
        private string Button(PanelConnection c, string id, bool down, string action)
        {
            if (stopped || !hub.Current(c))
                return "superseded";
            if (string.IsNullOrEmpty(action))
                return "unbound";

            var room = c.Spec.Site.RoomId;
            var m = media[room];
            var cmd = c.Command(action, m.View, m.ActiveSlot, m.PowerAction);
            string result = null;
            // Active-only Mute can precede the first page update. Resolve just
            // this binding against the pending source. Other keys stay inactive.
            if (cmd == "Mute" || (action == "Inactive" && c.Spec.Map.Resolve(id, down, true) == "Mute"))
            {
                var capture = Capture(c.Spec);
                result = m.HoldMute(c.Spec.Map, () => !stopped && hub.Current(c),
                    () => owners[room].Control("Mute"),
                    outcome => capture?.Record(c.Spec.Prefix, DateTime.UtcNow, id, down, "startup", outcome));
                if (result != null)
                    return result;
            }

            if (cmd.StartsWith("Tile.", StringComparison.Ordinal))
            {
                var slot = c.Display(m.View).PageSlot;
                if (!down || !int.TryParse(cmd.Substring(5), out var app) ||
                    !(c.Spec.Map.Grids ?? Array.Empty<TileGrid>()).Any(g => g.Slot == slot &&
                        app >= g.FirstEvent && app < g.FirstEvent + g.Icons.Length))
                    return "inactive tile";

                result = owners[room].Control(RoomMap.AppEvent(app));
            }
            else if (cmd == "SelectSource" || cmd.StartsWith("Route.", StringComparison.Ordinal))
            {
                m.SelectSource(cmd == "SelectSource" ? 1 : int.Parse(cmd.Substring(6)));
                result = "request " + cmd;
            }
            else if (cmd == "PowerOff")
            {
                m.PowerOff();
                result = "request PowerOff";
            }
            else if (cmd == "Inactive" && action.StartsWith("Route.", StringComparison.Ordinal))
                result = "local " + action;
            else if (cmd == "Main" || cmd == "Inactive")
                result = cmd;
            else
            {
                if (cmd == "VolumeUpPressed" || cmd == "VolumeDownPressed" || cmd == "Mute")
                    m.CancelMute();
                result = owners[room].Control(cmd);
                if (result == "unmapped")
                    result = "unmapped " + cmd;
            }

            if (diagnostics)
            {
                lock (healthGate)
                {
                    if (diagnostics)
                        last = c.Spec.Prefix + " " + id + " " + cmd + " " + result;
                }
                Publish();
            }
            return result;
        }

        public void Dispose(){
            stopped = true;
            hub.Capture = null;
            foreach (var room in owners.Values)
                room.SetDiagnostics(false);
            notices.Dispose();
            hub.Dispose();
            playback?.Dispose();
            icons?.Dispose();
            coordinator?.Dispose();
            weather?.Dispose();
            foreach(var m in media.Values)m.Dispose();
        }
    }
}
