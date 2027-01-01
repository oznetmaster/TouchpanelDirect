#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TouchpanelDirect.Runtime {
    [DataContract]
    internal sealed class Binding {
        [DataMember(IsRequired=true)] public string Input;
        [DataMember] public string Press;
        [DataMember] public string Release;
        [DataMember] public string When;
    }

    [DataContract]
    internal sealed class ControlAlias {
        [DataMember(IsRequired=true)] public string Action;
        [DataMember(IsRequired=true)] public string Target;
    }
    [DataContract]
    internal sealed class SourceChoice {
        [DataMember] public bool? RetainWhileOn;
        [DataMember(EmitDefaultValue = false)] public bool ControlOnly;
        [DataMember] public int PageJoin;
        [DataMember] public string Name;
        [DataMember] public int Item;
        [DataMember(IsRequired=true)] public int Slot;
        [DataMember] public int Bank;
        [DataMember] public int FeedbackJoin;
        [DataMember] public ControlAlias[] Controls;
    }
    // A project describes physical joins, never network credentials or Home device IDs.
    [DataContract]
    internal sealed class Mapping {
        [DataMember(IsRequired=true)] public int Version;
        [DataMember(IsRequired=true)] public string Name;
        [DataMember] public int MainJoin;
        [DataMember] public bool HomeFollowsSource;
        [DataMember] public int StatusJoin;
        [DataMember] public int ControlOfflineJoin;
        [DataMember] public int SelectorId;
        [DataMember] public int SelectedItem;
        [DataMember] public SourceChoice[] Sources;
        [DataMember] public TileGrid[] Grids;
        [DataMember] public PlaybackMap Playback;
        [DataMember] public PlaybackMap[] Players;
        internal IEnumerable<PlaybackMap> AllPlayers(){
            if(Playback!=null)yield return Playback;
            if(Players!=null)foreach(var p in Players)yield return p;
        }
        internal PlaybackMap ForPlayer(int slot){
            if(Playback!=null&&Playback.Slot==slot)return Playback;
            if(Players!=null)foreach(var p in Players)if(p.Slot==slot)return p;
            return null;
        }
        internal const int MaxSources=32;
        readonly static string[] navigation={"Up","Down","Left","Right","Select","Menu","Guide","Back","Exit","Play","Pause","Info","ChannelUp","ChannelDown","Rewind","FastForward","Stop","Record","Enter","Red","Green","Yellow","Blue","Text","Search","Digit1","Digit2","Digit3","Digit4","Digit5","Digit6","Digit7","Digit8","Digit9","Digit0","SkipBack","SkipForward"};
        static readonly string[] extended={"Info","ChannelUp","ChannelDown","Rewind","FastForward","Stop","Record","Enter","Red","Green","Yellow","Blue","Text","Search","Digit1","Digit2","Digit3","Digit4","Digit5","Digit6","Digit7","Digit8","Digit9","Digit0","SkipBack","SkipForward"};
        SourceChoice[] bySlot;
        [DataMember] public OutputMap[] Outputs;
        [DataMember] public bool VolumeRepeat;
        [DataMember] public int InactiveWidget;
        [DataMember(IsRequired=true)] public Binding[] Bindings;
        Dictionary<string,Binding> inputs;
        HashSet<int> widgets;
        static readonly HashSet<string> actions=new HashSet<string>(StringComparer.Ordinal){
            "Main","TogglePower","SelectSource","PowerOff","Last","Exit",
            "Up","Down","Left","Right","Select","Menu","Guide","Back","Play","Pause",
            "VolumeUpPressed","VolumeUpReleased","VolumeDownPressed","VolumeDownReleased","Mute",
            "Info","ChannelUp","ChannelDown","Rewind","FastForward","Stop","Record","Enter","Red","Green","Yellow","Blue","Text","Search","Digit1","Digit2","Digit3","Digit4","Digit5","Digit6","Digit7","Digit8","Digit9","Digit0","SkipBack","SkipForward",
            "Custom1","Custom2","Custom3","Custom4","Custom5","Custom6","Custom7","Custom8"
        };
        internal bool Supports(int id){return widgets.Contains(id);}
        internal static string Input(int group,int number,int widget){
            return (group==2?"K":group==1?"D":"S"+widget+".")+number;
        }
        internal bool TracksInput(string input)
        {
            if (input.StartsWith("K", StringComparison.Ordinal) || inputs.ContainsKey(input))
                return true;

            if (Grids != null)
                foreach (var grid in Grids)
                    if (grid.Matches(input) || input == grid.Prev || input == grid.Next || input == grid.Toggle)
                        return true;

            return false;
        }

        internal string Resolve(string input,bool down,bool active){
            Binding b;
            if(!inputs.TryGetValue(input,out b))return null;
            string value=down?b.Press:b.Release;
            if(value==null)return null;
            return b.When=="Active"&&!active ? "Inactive" : value;
        }
        internal static Mapping Load(string json){
            Check(!string.IsNullOrWhiteSpace(json),"Missing panel profile");
            Check(json.Length<=16384,"Profile exceeds 16384 characters");
            Mapping m;
            try{m=Decode<Mapping>(json);}
            catch(Exception){throw new InvalidDataException("Invalid profile JSON or missing required fields");}
            Check(m!=null&&m.Version==1&&!string.IsNullOrWhiteSpace(m.Name)&&m.Name.Length<=64,"Expected a named version 1 profile");
            Check(m.MainJoin>=0&&m.MainJoin<=32768&&m.StatusJoin>=0&&m.StatusJoin<=65535,"Invalid page or status join");
            Check(m.SelectorId>=0&&m.SelectorId<=65535&&m.SelectedItem>=0&&m.SelectedItem<=65535&&
                  (m.SelectorId==0)==(m.SelectedItem==0),"SelectorId and SelectedItem must be set together");
            Check(m.InactiveWidget>=0&&m.InactiveWidget<=65535&&(m.InactiveWidget==0||m.InactiveWidget!=m.SelectorId),"Invalid inactive widget");
            Check(m.Bindings!=null&&m.Bindings.Length>0&&m.Bindings.Length<=256,"Expected 1 to 256 bindings");
            m.inputs=new Dictionary<string,Binding>(StringComparer.Ordinal);
            m.widgets=new HashSet<int>();
            if(m.SelectorId!=0)m.widgets.Add(m.SelectorId);
            if(m.Sources==null)m.Sources=new[]{new SourceChoice{Slot=1,Bank=1,Item=m.SelectedItem}};
            m.bySlot=new SourceChoice[MaxSources+1];
            var items=new HashSet<int>();
            var feedback=new HashSet<int>{m.MainJoin,17229,17230,17547};
            Check(m.MainJoin==0||(m.MainJoin!=17229&&m.MainJoin!=17230&&m.MainJoin!=17547),"Reserved main join");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var source in m.Sources){
                Check(source!=null && source.Slot>=1 && source.Slot<=MaxSources && m.bySlot[source.Slot]==null,"Invalid or duplicate source slot");
                m.bySlot[source.Slot]=source;
                Check(source.Bank >= 0 && source.Bank <= MaxSources, "Invalid event bank");
                Check(!source.ControlOnly || (source.Slot > 1 && source.Bank > 0 && source.PageJoin > 0),
                    "A controls-only page needs a secondary source, an event bank and a page join");
                if(source.Slot==1){
                    Check(String.IsNullOrEmpty(source.Name),"Primary name comes from SourceName");
                    Check(source.Item==0||source.Item==m.SelectedItem,"Primary item differs");
                    source.Item=m.SelectedItem;
                }else{
                    Check(!String.IsNullOrWhiteSpace(source.Name) && source.Name.Length<=96 && names.Add(source.Name.Trim()),"Invalid source name");
                    source.Name=source.Name.Trim();
                }
                Check(source.Item==0||(m.SelectorId>0&&source.Item>0&&source.Item<=65535&&items.Add(source.Item)),"Invalid or duplicate source item");
                Check(source.FeedbackJoin==0||(source.FeedbackJoin>0&&source.FeedbackJoin<=32768&&feedback.Add(source.FeedbackJoin)),"Invalid source feedback");
                Check(source.PageJoin==0||(source.PageJoin>0&&source.PageJoin<=32768&&feedback.Add(source.PageJoin)),"Invalid source page join");
                var seen=new HashSet<string>();
                foreach(var alias in source.Controls??new ControlAlias[0]){
                    Check(alias!=null&&ValidAction(alias.Action)&&seen.Add(alias.Action),"Invalid or duplicate control alias");
                    Check(alias.Target=="Ignore"||Array.IndexOf(navigation,alias.Target)>=0||
                        (actions.Contains(alias.Target)&&alias.Target.StartsWith("Custom",StringComparison.Ordinal)),"Invalid control target");
                }
            }
            Check(m.bySlot[1]!=null,"Missing primary source");
            foreach(var b in m.Bindings){
                Check(b!=null&&!string.IsNullOrEmpty(b.Input),"Missing input");
                string id=b.Input;
                string[] parts=id.Substring(1).Split('.');
                int group=id[0]=='K'?2:id[0]=='D'?1:id[0]=='S'?3:0;
                Check(group!=0&&parts.Length==(group==3?2:1),"Use K8, D217 or S1002.2 format");
                int join=Decimal(parts[parts.Length-1],1,32768,"join");
                int widget=group==3?Decimal(parts[0],1,65535,"widget"):0;
                Check(id==Input(group,join,widget)&&!m.inputs.ContainsKey(id),"Noncanonical or duplicate input "+id);
                if(group==3){
                    Check(widget!=m.InactiveWidget,"Inactive widget cannot be mapped");
                    m.widgets.Add(widget);
                }
                // Older profiles used the room state to turn a second Power
                // report into a source selection. Power always means room off.
                if(b.Press=="TogglePower") b.Press="PowerOff";
                if(b.Release=="TogglePower") b.Release="PowerOff";
                Check(b.When==null||b.When=="Always"||b.When=="Active","Unknown condition for "+id);
                Check((b.Press!=null||b.Release!=null)&&(b.Press==null||m.Accept(b.Press))&&
                      (b.Release==null||m.Accept(b.Release)),"Invalid action for "+id);
                Check(m.MainJoin!=0||(b.Press!="Main"&&b.Release!="Main"),"Main action needs MainJoin");
                m.inputs.Add(id,b);
            }
            if(m.Outputs==null)m.Outputs=new OutputMap[0];
            Check(m.Outputs.Length<=32,"At most 32 feedback outputs");
            var used=new HashSet<string>{"D"+m.MainJoin,"S"+m.StatusJoin,"D17229","D17230","D17547"};
            foreach(var src in m.Sources){used.Add("D"+src.FeedbackJoin);used.Add("D"+src.PageJoin);}
            foreach(var output in m.Outputs){
                Check(output!=null && output.Field!=null && output.Field.StartsWith("Weather.",StringComparison.Ordinal),"Missing weather feedback output");output.Validate();
                Check(used.Add(output.Join),"Feedback collision: "+output.Join);
            }
            Check(m.ControlOfflineJoin==0||(m.ControlOfflineJoin>0&&m.ControlOfflineJoin<=32768&&
                used.Add("D"+m.ControlOfflineJoin)),"Control warning join collision");
            var playerSlots=new HashSet<int>();
            foreach(var player in m.AllPlayers()){
                Check(player!=null&&player.Slot>=1&&player.Slot<=MaxSources&&m.bySlot[player.Slot]!=null&&playerSlots.Add(player.Slot),"Missing or duplicate playback source slot");
                player.Validate(used);
            }
            if(m.Grids!=null){
                var gridSlots=new HashSet<int>();var events=new HashSet<int>();
                // Paging keys may be shared between sources. A subpage button
                // must never shadow a paging key from another source.
                var paging = new HashSet<string>();
                foreach (var item in m.Grids)
                {
                    if (item?.Prev != null) paging.Add(item.Prev);
                    if (item?.Next != null) paging.Add(item.Next);
                }
                foreach(var g in m.Grids){
                    Check(g!=null&&g.Slot>=1&&g.Slot<=MaxSources&&m.bySlot[g.Slot]!=null&&gridSlots.Add(g.Slot),"Invalid grid source");
                    g.Validate(used,events,m.inputs,paging);
                    if (g.RokuIcons) g.BindRoku(m.ForPlayer(g.Slot)?.Source);
                }
            }
            foreach(var player in m.AllPlayers())if(player.IconIds!=null){
                player.Grid=m.Grids==null?null:Array.Find(m.Grids,g=>g.Slot==player.Slot);
                Check(player.Grid!=null&&!player.Grid.Dynamic&&player.Grid.Icons.Length==player.IconIds.Length,"Missing playback grid or icon IDs");
                var ids=new HashSet<string>();
                foreach(var id in player.IconIds)Check(!string.IsNullOrEmpty(id)&&id.Length<=80&&ids.Add(id),"Invalid playback icon ID");
            }
            return m;
        }
        static bool ValidAction(string action){
            return actions.Contains(action)||(!String.IsNullOrEmpty(action)&&action.StartsWith("Local.",StringComparison.Ordinal)&&action.Length>6&&action.Length<=64);
        }
        bool Accept(string action){
            if(action.StartsWith("Route.",StringComparison.Ordinal)){
                int n=Decimal(action.Substring(6),1,MaxSources,"source slot");
                return action=="Route."+n && bySlot[n]!=null;
            }
            return ValidAction(action);
        }
        // The room owns the route slots, event banks and app assignments.
        // A handset can use different joins, item numbers and button actions.
        internal void CheckRoom(Mapping room){
            foreach(var src in Sources){
                var shared=room.bySlot[src.Slot];
                Check(shared!=null&&shared.Name==src.Name&&shared.Bank==src.Bank,
                    "Wi-Fi profile must use the room source and event bank at slot "+src.Slot);
            }
        }
        internal int ItemFor(string status){
            foreach(var s in Sources)if(s.Slot!=1&&s.Name==status)return s.Item;
            return SelectedItem;
        }
        internal int PageFor(int slot){
            return slot>0&&bySlot[slot]!=null?bySlot[slot].PageJoin:0;
        }
        internal static IEnumerable<string> ControlEvents(){
            foreach(string cmd in new[]{"VolumeUpPressed","VolumeUpReleased","VolumeDownPressed","VolumeDownReleased","Mute"})
                yield return cmd;
            for(int n=1;n<=8;n++)yield return "Custom"+n;
            for (int bank = 1; bank <= MaxSources; bank++)
                foreach(string cmd in navigation){
                    if(bank==1&&cmd=="Exit")continue;
                    yield return bank==1&&Array.IndexOf(extended,cmd)<0?cmd:"Source"+bank+cmd;
                }
        }
        internal string Route(string action,int slot){
            var s=bySlot[slot];
            if(s!=null&&s.Controls!=null)
                foreach(var alias in s.Controls)if(alias.Action==action){action=alias.Target;break;}
            if(action=="Ignore"||action=="Last"||action.StartsWith("Local.",StringComparison.Ordinal))return "Inactive";
            if(Array.IndexOf(navigation,action)<0)return action;
            if(s==null||s.Bank==0)return "Inactive";
            if(s.Bank==1&&Array.IndexOf(extended,action)<0)return action=="Exit"?"Back":action;
            return "Source"+s.Bank+action;
        }
        internal static int Decimal(string s,int min,int max,string label){
            int value;
            Check(int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out value)&&value>=min&&value<=max,"Invalid "+label);
            return value;
        }
        internal static void Check(bool ok,string error){if(!ok)throw new InvalidDataException(error);}
        internal static T Decode<T>(string json){
            using(var file=new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(file);
        }
    }

    // Publish power and source together. Null means no confirmed page transition,
    // zero means off, -1 means a different, unmapped input, positive means a profile slot.
    internal sealed class MediaView {
        internal readonly string Status;
        internal readonly int? PageSlot;
        internal MediaView(string status,int? pageSlot){Status=status;PageSlot=pageSlot;}
    }
    // A zero source ID sometimes follows a confirmed route while the room stays on.
    internal sealed class MediaSelection {
        int remembered;
        internal bool Retained {get;private set;}
        internal void Clear(){remembered=0;Retained=false;}
        internal static string Power(bool on,bool off){return on?"PowerOff":off?"SelectSource":"Inactive";}
        internal int Resolve(Mapping map,int[] routes,bool on,int current){
            Retained=false;
            if(!on){Clear();return 0;}
            int id=current==0?remembered:current;
            int slot=id>0?Array.IndexOf(routes,id):0;
            if(slot<=0){Clear();return 0;}
            var choice=Array.Find(map.Sources,s=>s.Slot==slot);
            remembered=choice!=null&&choice.RetainWhileOn!=false?id:0;
            if(current==0&&remembered==0)return 0;
            Retained=current==0;
            return slot;
        }
    }
    internal sealed class Installation {
        internal volatile PlaybackFeed Playback;
        internal readonly string Host, Room, Source;
        internal readonly int Minutes, RoomId;
        internal readonly Mapping Map;
        internal readonly bool HasCoordinates;
        internal readonly double Latitude,Longitude;

        // IP-only platform rooms do not register a gateway or create dummy RF endpoints.
        internal Installation(string host,int location,string label,string source,int minutes,
                              double? lat,double? lon,string profile){
            Host=Address(host);RoomId=location;Room=label;Source=source;Minutes=minutes;
            Mapping.Check(!string.IsNullOrWhiteSpace(label)&&!string.IsNullOrWhiteSpace(source),"Invalid room or primary source");
            Mapping.Check(lat.HasValue==lon.HasValue&&(!lat.HasValue||
                (Math.Abs(lat.Value)<=90&&Math.Abs(lon.Value)<=180)),"Invalid coordinates");
            HasCoordinates=lat.HasValue;Latitude=lat??0;Longitude=lon??0;
            Map=Mapping.Load(profile);

        }
        internal static int Hex(string text,string name){
            int v=0;
            Mapping.Check(text.Length==2&&int.TryParse(text,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out v)&&v>=3&&v<=254,"Invalid "+name+" (two hex digits 03-FE)");
            return v;
        }
        internal static string Address(string text){
            IPAddress ip;
            Mapping.Check(IPAddress.TryParse(text,out ip)&&ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&ip.ToString()==text&&text!="0.0.0.0"&&ip.GetAddressBytes()[0]<224,"Expected IPv4 host address");
            return ip.ToString();
        }
    }
}
