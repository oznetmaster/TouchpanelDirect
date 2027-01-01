#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace TouchpanelDirect.Runtime {

    internal sealed class PanelSpec {
        [DataContract] sealed class Entry {
            [DataMember(IsRequired=true)] public string Kind, Address, IpId;
            [DataMember(IsRequired=true)] public int Room;
            [DataMember] public string Project, ProfileJson, RfId;

        }
        internal readonly string Address, Project, Prefix;
        internal readonly int Id, Room, Rf;
        internal readonly bool Go, Touchpanel, ConnectionTest;
        internal string Description {get{return Rf != 0 ? "TSR-302" : Go?Project:Touchpanel?"Touchpanel":"TSR-310";}}
        internal readonly Mapping Map;
        internal readonly Installation Site;
        readonly string profile;

        internal static string FirstProfile(string json){
            Mapping.Check(!string.IsNullOrWhiteSpace(json)&&json.Length<=65536,"Invalid panel list");
            var entries=Mapping.Decode<Entry[]>(json);
            Mapping.Check(entries!=null&&entries.Length>0&&!string.IsNullOrWhiteSpace(entries[0].ProfileJson),"Missing room profile");
            return entries[0].ProfileJson;
        }
        PanelSpec(Installation root,Entry e){
            
            bool remote = e != null && e.Kind == "TSR-302";
            Mapping.Check(remote || (e != null && e.RfId == null), "Only a TSR-302 uses an RF ID");
            Mapping.Check(e!=null&&(remote||e.Kind=="Go"||e.Kind=="TSR-310"||e.Kind=="Touchpanel"),"Use Touchpanel, Go or TSR-310 for panel Kind");
            Touchpanel=e.Kind=="Touchpanel";Go=e.Kind=="Go";
            Room = e.Room;
            Site = Room == root.RoomId ? root : null;
            Mapping.Check(Site!=null,"Panel room must match its configured room");
            Address=Installation.Address(e.Address??"");
            Mapping.Check(Address!=root.Host,"Invalid panel address");
            Id=Installation.Hex(e.IpId??"","panel IP ID");Prefix="IP"+Id.ToString("X2");
            if (remote)
            {
                Rf = Installation.Hex(e.RfId ?? "", "RF ID");
                Mapping.Check(!string.IsNullOrWhiteSpace(e.ProfileJson), "Missing remote profile");
                Prefix = "IP" + Id.ToString("X2") + "/RF" + Rf.ToString("X2");
            }
            Project=e.Project;
            Mapping.Check(Go ? Project != null && Regex.IsMatch(Project, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,62}\z")
                : Project == null, "Only Go endpoints use a project name");
            profile = e.ProfileJson;
            Map = Mapping.Load(profile);
            Map.CheckRoom(Site.Map);
            ConnectionTest = Map.Bindings.Any(b => b.Press == "Local.ConnectionTest" || b.Press == "Local.ResetTest");
            if (ConnectionTest)
            {
                Mapping.Check(Go && Map.StatusJoin == 1 && Map.Bindings.Length == 2 &&
                    Map.Bindings.All(b => b.Release == null && (b.When == null || b.When == "Always")) &&
                    Map.Bindings.Any(b => b.Input == "D1" && b.Press == "Local.ConnectionTest") &&
                    Map.Bindings.Any(b => b.Input == "D2" && b.Press == "Local.ResetTest") &&
                    Map.Grids == null && Map.MainJoin == 0 && Map.Sources.Length == 1,
                    "Go connection test needs only D1 test, D2 reset and S1 status.");
            }
        }
        internal bool SameTransport(PanelSpec b) =>
            b != null && Id == b.Id && Address == b.Address && Go == b.Go && Touchpanel == b.Touchpanel &&
            (Rf != 0) == (b.Rf != 0) && Project == b.Project && ConnectionTest == b.ConnectionTest;

        internal bool Equivalent(PanelSpec b){
            // Called only for panel-list/profile edits within an unchanged room configuration.
            return SameTransport(b) && Rf == b.Rf && Room == b.Room && profile == b.profile;
        }
        internal static PanelSpec[] LoadPlatform(Installation site, string json)
        {
            FirstProfile(json);
            var entries = Mapping.Decode<Entry[]>(json);
            return Array.ConvertAll(entries, item => new PanelSpec(site, item));
        }

        internal static void ValidatePlatform(PanelSpec[] all)
        {
            foreach (var group in all.GroupBy(p => p.Room))
            {
                var apps = new Dictionary<int, string>();
                var players = new Dictionary<int, string>();
                foreach (var panel in group)
                foreach (var grid in panel.Map.Grids ?? Array.Empty<TileGrid>())
                {
                    if (grid.Dynamic)
                    {
                        if (players.TryGetValue(grid.Slot, out var player))
                            Mapping.Check(player == grid.Player, "Panels disagree on the player for this source slot");
                        players[grid.Slot] = grid.Player;
                        continue;
                    }
                    var ids = panel.Map.ForPlayer(grid.Slot)?.IconIds;
                    for (int index = 0; index < grid.Icons.Length; index++)
                    {
                        var eventId = grid.FirstEvent + index;
                        var target = grid.Slot + "/" + (ids == null ? grid.Icons[index] : ids[index]);
                        if (apps.TryGetValue(eventId, out var existing))
                            Mapping.Check(existing == target, "Conflicting app event assignments in this room");
                        apps[eventId] = target;
                    }
                }
            }
            var peers = new Dictionary<int, PanelSpec>();
            var addresses = new HashSet<string>();
            var handsets = new HashSet<int>();
            foreach (var p in all)
            {
                PanelSpec peer;
                if (!peers.TryGetValue(p.Id, out peer))
                {
                    Mapping.Check(addresses.Add(p.Address), "One IP ID per gateway or IP panel");
                    peers.Add(p.Id, p);
                }
                else
                    Mapping.Check(p.Rf != 0 && peer.Rf != 0 && peer.Address == p.Address,
                        "IP ID already assigned to another device");

                Mapping.Check(handsets.Add((p.Id << 8) | p.Rf), "RF ID already assigned on this gateway");
            }
        }
    }
}
