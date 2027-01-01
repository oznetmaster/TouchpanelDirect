#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
namespace TouchpanelDirect.Runtime {
    [DataContract]
    internal sealed class TileGrid {
        [DataMember(IsRequired=true)] public int Slot,Press,Visible;
        [DataMember] public int Graphic, FirstEvent;
        [DataMember] public string Player;
        [DataMember] public int Label, PageLabel;
        [DataMember] public Artwork[] Art;
        [DataMember] public string AppleStores;
        [DataMember] public bool RokuIcons;
        internal string RokuHost;
        internal Func<string,System.Threading.Tasks.Task<System.IO.Stream>> LiveImage;
        internal Func<string, bool> RokuPrepared;
        internal Func<string, bool> RokuRequested;
        internal Action LeaveRokuPage;
        internal volatile GridTrace History;
        internal Func<string> IconSummary;
        internal void BindRoku(string source)
        {
            string host = source != null && source.StartsWith("roku:",StringComparison.Ordinal) ? source.Substring(5) : "";
            Mapping.Check(Dynamic && Player.StartsWith("roku:",StringComparison.Ordinal) && Graphic > 0 &&
                System.Net.IPAddress.TryParse(host, out var ip) && ip.ToString() == host && ip.GetAddressBytes().Length == 4,
                "Live icons require the Roku playback address for this slot");
            var b = System.Net.IPAddress.Parse(host).GetAddressBytes();
            Mapping.Check(b[0]==10 || b[0]==192 && b[1]==168 || b[0]==172 && b[1]>=16 && b[1]<=31,
                "Live Roku icons require a private IPv4 address");
            RokuHost = host;
        }
        [DataMember] public int ImagePages, ImageVisible;
        [DataMember] public int ImageRevealMs, LabelSize;
        internal Func<string, string> ResolveIcon;
        // True only for a definitive miss. An unresolved URL is otherwise pending.
        internal Func<string,bool> IconMissing;
        internal Func<int> IconRevision;
        internal Action Opened;
        // Producer threads only post changes. Each connection consumes its own
        // generation on the existing CIP writer, including after sleep.
        private int generation;
        internal int Generation => System.Threading.Volatile.Read(ref generation);
        internal Action Changed;
        internal void SignalChange(){
            System.Threading.Interlocked.Increment(ref generation);
            Changed?.Invoke();
        }
        // A project reserves four blocks of 100 joins. Both values are zero
        // for existing profiles with a single set of reusable tile objects.
        [DataMember] public int SubpageBase, SubpageCount;
        internal int Layers => Math.Max(1, ImagePages);
        [DataMember] public string Toggle;
        [DataMember] public int ControlsVisible, AppsVisible;
        [DataMember] public bool StartControls;
        [DataContract]
        internal sealed class Artwork
        {
            [DataMember(IsRequired=true)] public string Id, Icon;
        }

        internal bool Dynamic => Player != null;
        internal int SourceId { get; private set; }
        internal Func<Tuple<string[], string[], Func<string, bool>>> ReadCatalog;
        internal Tuple<string[], string[], Func<string, bool>> Catalog() => ReadCatalog?.Invoke();

        internal string IconFor(string host, string id)
        {
            if (Art != null)
                foreach (var item in Art)
                    if (item.Id == id)
                        return "http://" + host + ":" + ProjectHost.ICON_PORT + "/" + item.Icon + ".png";
            if (AppleStores != null && AppleSymbols.PathFor(id) is string path)
                return "http://" + host + ":" + ProjectHost.ICON_PORT + path;
            return ResolveIcon?.Invoke(id) ?? "";
        }
        // Missing PageSize preserves the 3 x 3 handheld contract.
        [DataMember] public int? PageSize;
        internal int Capacity { get {return PageSize??9;} }
        [DataMember] public string Prev,Next;
        [DataMember] public string[] Icons;
        internal void Validate(HashSet<string> used,HashSet<int> events,Dictionary<string,Binding> inputs,HashSet<string> paging){
            int count = Capacity;
            Mapping.Check(count >= 1 && count <= 72, "Invalid app page size");
            Mapping.Check(LabelSize == 0 || (Dynamic && LabelSize >= 10 && LabelSize <= 40),
                "Use 10 to 40 for an app caption size");
            Mapping.Check(ImageRevealMs == 0 || (ImageVisible > 0 && ImageRevealMs >= 100 && ImageRevealMs <= 5000),
                "Use 100 to 5000 ms for a background image reveal");
            if (AppleStores != null)
            {
                var stores = AppleStores.Split(',');
                var codes = new HashSet<string>(StringComparer.Ordinal);
                Mapping.Check(Dynamic && Player.StartsWith("apple:", StringComparison.Ordinal) && Graphic > 0 &&
                    stores.Length <= 6 && Array.TrueForAll(stores, code => code.Length == 2 &&
                    code[0] >= 'a' && code[0] <= 'z' && code[1] >= 'a' && code[1] <= 'z' && codes.Add(code)),
                    "Use up to six distinct lower-case country codes for Apple artwork");
            }
            if (ImagePages != 0 || ImageVisible != 0)
            {
                Mapping.Check(Dynamic && ImagePages >= 2 && ImagePages <= 8 && Graphic > 0 &&
                    Graphic <= 65536 - ImagePages * count && ImageVisible > 0 && ImageVisible <= 32769 - ImagePages * count,
                    "Invalid retained image layers");
                for (int i = 0; i < ImagePages * count; i++)
                    Mapping.Check(used.Add("D" + (ImageVisible + i)) && !inputs.ContainsKey("D" + (ImageVisible + i)) &&
                        (i < count || used.Add("S" + (Graphic + i))), "Overlapping image joins");
            }
            if (Toggle != null)
            {
                Mapping.Check(Dynamic && Toggle.Length > 1 && Toggle[0] == 'D' && !inputs.ContainsKey(Toggle) &&
                    Toggle != Prev && Toggle != Next && used.Add(Toggle), "Use a separate grid toggle button");
                int toggle = Mapping.Decimal(Toggle.Substring(1), 1, 32768, "App toggle join");
                Mapping.Check(Toggle == "D" + toggle && ControlsVisible > 0 && ControlsVisible <= 32768 &&
                    AppsVisible > 0 && AppsVisible <= 32768 && used.Add("D" + ControlsVisible) &&
                    used.Add("D" + AppsVisible), "Invalid grid view joins");
            }
            else
                Mapping.Check(!StartControls && ControlsVisible == 0 && AppsVisible == 0, "Missing app toggle");
            if (Dynamic)
            {
                string[] parts = Player.Split(':');
                Mapping.Check(parts.Length == 2 && (parts[0] == "apple" || parts[0] == "roku"), "Use apple: or roku: with a Home media source ID");
                SourceId = Mapping.Decimal(parts[1], 1, int.MaxValue, "Home media source ID");
                Mapping.Check(parts[1] == SourceId.ToString(System.Globalization.CultureInfo.InvariantCulture), "Noncanonical source ID");
                Mapping.Check(FirstEvent == 0 && (Icons == null || Icons.Length == 0), "Dynamic apps cannot have fixed events or positions");
                Icons = Array.Empty<string>();
                Mapping.Check(Label > 0 && Label <= 65536 - count, "Dynamic tiles require serial labels");
                Mapping.Check(PageLabel == 0 || (PageLabel > 0 && PageLabel <= 65535 && used.Add("S" + PageLabel)), "Invalid app page label");
                if (Art != null)
                {
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    Mapping.Check(Graphic > 0 && Art.Length <= 512, "Check artwork joins and count");
                    foreach (var art in Art)
                        Mapping.Check(art != null && !string.IsNullOrWhiteSpace(art.Id) && art.Id.Length <= 256 &&
                            ids.Add(art.Id) && ValidIcon(art.Icon), "Invalid or duplicate app artwork");
                }
            }
            else
            {
                Mapping.Check(Label == 0 && PageLabel == 0 && Art == null, "App labels and artwork require a dynamic player");
                Mapping.Check(Icons != null && Icons.Length >= 1 && Icons.Length <= 72 && FirstEvent >= 1 && FirstEvent <= 73 - Icons.Length, "Invalid tile range");
            }

            Mapping.Check(Press > 0 && Press <= 32769 - count && Visible > 0 && Visible <= 32769 - count &&
                (Graphic > 0 || Dynamic && Graphic == 0) && Graphic <= 65536 - count, "Invalid grid joins");
            if(Dynamic||Prev!=null||Next!=null||Icons.Length>count){
                Mapping.Check(Prev!=Next,"Duplicate or missing paging control");
                foreach(string k in new[]{Prev,Next}){
                    Mapping.Check(k!=null&&k.Length>=2&&(k[0]=='K'||k[0]=='D'),"Invalid paging input");
                    Mapping.Decimal(k.Substring(1),1,32768,"paging control");
                }
            }
            for(int i=0;i<count;i++){
                string key="D"+(Press+i);
                Mapping.Check(!inputs.ContainsKey(key)&&key!=Prev&&key!=Next&&used.Add(key)&&used.Add("D"+(Visible+i))&&(Graphic == 0 || used.Add("S"+(Graphic+i))) &&
                    (!Dynamic || used.Add("S"+(Label+i))),"Overlapping grid joins");
            }
            for(int i=0;i<Icons.Length;i++){
                string s=Icons[i];
                Mapping.Check(ValidIcon(s)&&events.Add(FirstEvent+i),"Invalid icon or duplicate event");
            }
            if (SubpageBase != 0 || SubpageCount != 0)
            {
                Mapping.Check(Dynamic && Graphic > 0 && SubpageBase > 0 && SubpageBase <= 32768 - 399 &&
                    SubpageCount > 0 && SubpageCount <= 100 / count, "Invalid app subpage range");
                void Reserve(int number)
                {
                    string key = "D" + number;
                    Mapping.Check(!inputs.ContainsKey(key) && !paging.Contains(key) &&
                        used.Add(key), "App subpage digital join collision: " + key);
                }
                for (int page = 0; page < SubpageCount; page++)
                    Reserve(SubpageBase + page);
                for (int i = 0; i < SubpageCount * count; i++)
                {
                    int label = SubpageBase + 100 + i;
                    int image = SubpageBase + 200 + i;
                    Reserve(label);
                    Reserve(image);
                    Reserve(SubpageBase + 300 + i);
                    Mapping.Check(used.Add("S" + label) && used.Add("S" + image),
                        "App subpage serial join collision");
                }
            }
        }
        private static bool ValidIcon(string value) => value != null && value.Length == 12 &&
            Array.TrueForAll(value.ToCharArray(), c => "0123456789abcdef".IndexOf(c) >= 0);

        internal bool Matches(string input){
            int k;
            return input.Length>1&&input[0]=='D'&&int.TryParse(input.Substring(1),out k)&&k>=Press&&k<Press+Capacity;
        }
        internal int Last { get{return (Icons.Length-1)/Capacity;} }
        internal string Url(string host,int index){
            return "http://"+host+":"+ProjectHost.ICON_PORT+"/"+Icons[index]+".png";
        }
    }
}
