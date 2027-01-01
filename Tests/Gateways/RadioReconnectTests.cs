// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using TouchpanelDirect.Runtime;

internal static class RadioReconnectTests
{
    // Receive framing from gateway startup and RF 05 join-list captures.
    // No stored site details or network access are needed for this replay.
    const string Master = "0500050000020300";
    const string Full = "05000C000009200506032205000000";
    const string Group = "05003200002F200504033D010005060323010000000504033E01000506032205000000050A03220002000000D800D70504033D0100";
    const string Handset = "0500080000052005020300";
    const string Keypad = "05000B0000082005052001020300";
    const string Lit = "050009000006200503004DC3";

    public static void Run()
    {
        var connection = new PanelConnection(null, null);
        int updates = 0;
        for (int i = 0; i < 1000; ++i)
            if (connection.FeedbackChanged(new MediaView("Playing", 1), false)) ++updates;
        if (updates != 1 ||
            !connection.FeedbackChanged(new MediaView("Playing", 3), false) ||
            !connection.FeedbackChanged(new MediaView("Playing", 3), true) ||
            !connection.FeedbackChanged(new MediaView("Paused", 3), true) ||
            connection.FeedbackChanged(new MediaView("Paused", 3), true))
            throw new Exception("Status, source and warning transitions must each refresh once");
        connection.Rebind(null);
        if (!connection.FeedbackChanged(new MediaView("Paused", 3), true))
            throw new Exception("Rebound connection needs fresh feedback");
        Console.WriteLine("PASS equivalent snapshots do not flood panel or gateway feedback");
        Replay("apple:12",0,true,true,true,true);
        Replay("roku:13",0,true,true,true,true);
        Replay("apple:12",0,true,true,true);
        Replay("roku:13",0,true,true,true);
        Replay("apple:12", 0, true, true);
        Replay("roku:13", 0, true, true);
        Replay("apple:12", 0, true);
        Replay("apple:12", 1400);
        Replay("apple:12", 1400, true);
        Replay("roku:13", 3200);
        Replay("roku:13", 3200, true);
        Replay("roku:13", 0, true);
        Console.WriteLine("PASS gateway, handset, keypad and grouped full-list reconnects on Apple TV and Roku");
    }

    static void Replay(string player, int reveal, bool live = false, bool insertion = false, bool sub = false, bool absent = false)
    {
        string profile = JsonSerializer.Serialize(new {
            Name = "Radio", Version = 1, MainJoin = 215,
            Bindings = new[] { new { Input = "D1", Press = "Right" } },
            Sources = new object[] { new { Slot = 1, Bank = 1, Name = "" }, new { Slot = 3, Bank = 3, ControlOnly = true, PageJoin = 223, Name = "Browse" } },
            Grids = new[] { new { Slot = 1, Player = player, PageSize = 6, Press = 120,
                Visible = 130, Label = 140, Graphic = 160, ImagePages = 4, ImageVisible = 400,
                ImageRevealMs = reveal, Next = "K14", Prev = "K13" } }
        });
        if(absent)profile=profile.Replace("\"Bank\":1,", "\"Bank\":1,\"PageJoin\":221,");
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, profile);
        var handset = new { Kind = "TSR-302", Address = "192.0.2.2", IpId = "38", RfId = "05", Room = 101, ProfileJson = profile };
        var endpoint = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { handset })).Single();
        var legacy = Mapping.Load(profile.Replace("Right","TogglePower"));
        var connection = new PanelConnection(endpoint, null);
        foreach (string power in new[]{"PowerOff", "SelectSource", "Inactive"})
        {
            var action = legacy.Resolve("D1", true, power == "PowerOff");
            if (action != "PowerOff" || connection.Command(action, new MediaView("Test",0), 0, power) != "PowerOff")
                throw new Exception("Repeated room power must never select a source");
        }
        var on = new MediaView("Test",1);
        var off = new MediaView("Off",0);
        connection.Command("Route.3", on, 1, "PowerOff");
        if (connection.Command("PowerOff", on, 1, "PowerOff") != "PowerOff" ||
            connection.Display(on).PageSlot != 3 || connection.Display(off).PageSlot != 0)
            throw new Exception("Shutdown should go directly from local browsing to Off");
        var grid = endpoint.Map.Grids.Single();
        // Synthetic resolver below replaces the live conversion service.
        grid.RokuIcons = player.StartsWith("roku:");
        var names = Enumerable.Range(1,19).Select(i => "App" + i.ToString("D2")).ToArray();
        int launches = 0, revision = 0;
        var catalog = Tuple.Create(names, names, new Func<string,bool>(_ => { launches++; return true; }));
        grid.ReadCatalog = () => catalog;
        grid.ResolveIcon = id => "https://test.invalid/" + id + (id == "App07" ? "-" + revision : "") +
            (player.StartsWith("apple") ? ".jpg" : ".png");
        grid.IconRevision = () => revision;
        using var wire = new MemoryStream();
        var now = DateTime.UtcNow;
        int biggestBurst = 0, textSent = 0;
        var view = new MediaView("Test",1);
        var requests = new System.Collections.Generic.List<string>();
        var gw = CipSession.ForGateway(wire, n => { if(n.Contains("serial-request ")) requests.Add(n); }, new[] { endpoint });
        gw.RemoteActive = _ => true;
        gw.GridSelected = (_, g) => g == grid;
        gw.UtcNow = () => now;
        void Check(bool ok,string what)
        {
            if (!ok) throw new Exception(player + " " + what);
        }
        string Step(int ms,string hex = "")
        {
            now = now.AddMilliseconds(ms);
            wire.SetLength(0);
            if (hex != "")
            {
                wire.Write(Convert.FromHexString(hex));
                wire.Position = 0;
                gw.ReadAsync().GetAwaiter().GetResult();
            }
            gw.UpdateRemote(5,view,false);
            gw.FlushAsync().GetAwaiter().GetResult();
            var raw=wire.ToArray();
            if(insertion)
            {
                int serial = 0;
                for(int at=hex.Length/2;at+5<=raw.Length;)
                {
                    int end=at+3+raw[at+1]*256+raw[at+2];
                    if(end>raw.Length) throw new Exception("RF packet length");
                    if(end-at>=13 && raw[at+6]==32 && raw[at+7]==5 && raw[at+9]==21)
                    {
                        int join=1+256*raw[at+10]+raw[at+11];
                        if(join>=140 && join<146) { serial++; textSent++; }
                        if(join>=160 && join<184) serial++;
                    }
                    at=end;
                }
                biggestBurst=Math.Max(biggestBurst,serial);
            }
            return Encoding.Latin1.GetString(raw,hex.Length/2,raw.Length-hex.Length/2);
        }
        string Wait(int ticks) => string.Concat(Enumerable.Range(0,ticks).Select(_ => Step(200)));
        string Toggle(int join,bool on)
        {
            int bit=join-1;
            return Encoding.Latin1.GetString(new byte[] {(byte)bit, (byte)((bit>>8) | (on ? 0 : 128))});
        }
        void NoReset(string frames,string what)
        {
            Check(!frames.Contains("https://"),what+" resent URLs");
            for (int j=406;j<412;j++)
                Check(!frames.Contains(Toggle(j,false)),what+" hid active image "+j);
        }

        void ReturnToGrid()
        {
            view = new MediaView("Room Off", 0);
            Wait(5);
            view = new MediaView("Test", 1);
            var refresh = Wait(reveal==0 ? 41 : 23);
            if (reveal == 0)
                Check(!refresh.Contains("https://"), "retain addresses on source entry");
            else
            {
                int hidden = refresh.IndexOf(Toggle(400,false),StringComparison.Ordinal);
                Check(hidden >= 0, "source entry resets retained layer");
                Check(refresh.IndexOf(Toggle(400,true),StringComparison.Ordinal) > hidden &&
                    !refresh.Contains("https://"), "source entry URL count");
            }
            Check(!refresh.Contains(Toggle(401,true)), "fallback remains a name after source switch");
        }
        if (insertion)
        {
            if (!grid.RokuIcons) grid.AppleStores = "au,gb,us";
            else {
                grid.LiveImage = _ => null;
                grid.RokuRequested = _ => true;
                grid.RokuPrepared = _ => true;
            }
            string target = "";
            var items = names.ToList();
            TileGrid peer = null;
            void Publish() { grid.SignalChange(); peer?.SignalChange(); catalog = Tuple.Create(items.ToArray(), items.ToArray(),
                new Func<string,bool>(id => { target = id; return true; })); }
            Publish();
            string Url(string name) => "https://test.invalid/" + name + (grid.RokuIcons ? ".png" : ".jpg");
            string Packet(int join, string value)
            {
                int bit = join - 1;
                return Encoding.Latin1.GetString(new byte[] {(byte)(4+value.Length),21,(byte)(bit>>8),(byte)bit,3})+value;
            }
            // Replay the same six-slot map through a direct handheld and
            // the gateway. Strip only the transport address and outer framing.
            var directSpec = new { Kind = "TSR-310", Address = "192.0.2.3", IpId = "37", Room = 101,
                ProfileJson = profile };
            var direct = PanelSpec.LoadPlatform(site,JsonSerializer.Serialize(new[]{directSpec})).Single();
            var ipGrid = direct.Map.Grids.Single();
            if (sub) { grid.SubpageBase=4000; grid.SubpageCount=4; }
            ipGrid.RokuIcons = grid.RokuIcons;
            ipGrid.AppleStores = grid.AppleStores;
            peer = ipGrid;
            ipGrid.ReadCatalog = grid.ReadCatalog;
            ipGrid.ResolveIcon = grid.ResolveIcon;
            ipGrid.IconRevision = grid.IconRevision;
            ipGrid.LiveImage = grid.LiveImage;
            ipGrid.RokuPrepared = grid.RokuPrepared;
            ipGrid.RokuRequested = grid.RokuRequested;
            using var ipWire = new MemoryStream();
            var ip = new CipSession(ipWire, _ => {}, direct.Site, direct) { IsActive = () => true, UtcNow = () => now, GridSelected = (_,g) => true };
            string Direct(string hex="")
            {
                ipWire.SetLength(0);
                if(hex.Length!=0)
                {
                    ipWire.Write(Convert.FromHexString(hex));
                    ipWire.Position=0;
                    ip.ReadAsync().GetAwaiter().GetResult();
                }
                now=now.AddSeconds(1);
                ip.Update("Test",true,false,false,1);
                ip.FlushAsync().GetAwaiter().GetResult();
                return Encoding.Latin1.GetString(ipWire.ToArray(),hex.Length/2,(int)ipWire.Length-hex.Length/2);
            }
            string[] GridFrames(string encoded, bool gateway)
            {
                var a=Encoding.Latin1.GetBytes(encoded);
                var packets=new System.Collections.Generic.List<string>();
                for(int n=0;n+5<=a.Length;)
                {
                    int end=n+3+a[n+1]*256+a[n+2];
                    Check(end<=a.Length,"truncated CIP frame");
                    int p=n+5;
                    n=end;
                    if(gateway)
                    {
                        if (p+3>=end || a[p+1]!=32 || a[p+2]!=5) continue;
                        p+=3;
                    }
                    if(p+4>end) continue;
                    if(a[p+1]==21)
                    {
                        int j=1+256*a[p+2]+a[p+3];
                        if(!(j>=140 && j<146 || j>=160 && j<184)) continue;
                    }
                    else if (a[p+1]==0)
                    {
                        int j=1+a[p+2]+256*(a[p+3]&127);
                        if(!(j>=130 && j<136 || j>=400 && j<424)) continue;
                    }
                    else continue;
                    packets.Add(Convert.ToHexString(a,p,end-p));
                }
                return packets.ToArray();
            }
            void EqualFrames(string stage,string viaRadio,string viaIp)
            {
                var a=GridFrames(viaRadio,true);
                var b=GridFrames(viaIp,false);
                Check(a.Length>0 && a.SequenceEqual(b),stage+" RF/IP difference "+a.Length+"/"+b.Length+
                    " at "+a.Zip(b,(x,y)=>x==y).TakeWhile(eq=>eq).Count());
            }
            string Page(bool next) => Step(1,"05000C00000920050620010300"+(next?"0D00":"0C00"))+
                Step(1,"05000C00000920050620010300"+(next?"0D80":"0C80"))+Wait(41);
            if(absent)
            {
                // A quiet lit handset and one that lost the sleep report look
                // identical. Try once and keep recovery available on return.
                const string mainOnly="05001E00001B20051803230103020400D700010002000100020003000400060007";
                const string showPage="05000900000620050300DC00";
                view=new MediaView("Off",0);
                Step(0,Master);Step(5,Handset);Step(5,Full);Step(5,Lit);Wait(8);
                Step(1,"05000900000620050300D600");Wait(5);
                Step(90000);
                view=new MediaView("Test",1);
                items.RemoveAt(0);Publish();
                Check(Step(1).Contains(Toggle(221,true)), "silent lit handset needs the first source pulse");
                var absentFrames=Wait(60)+Step(100000);
                Check(!absentFrames.Contains(Toggle(221,true)) && !absentFrames.Contains(ProjectHost.BlankPath),
                    "no retries or grid burst while RF is silent");
                var onReturn=Step(1,Handset)+Step(10,Full)+Step(1,Lit)+Step(1,mainOnly)+Wait(7);
                Check(onReturn.Contains(Toggle(221,true)), "no source page after RF absence and status-only list");
                Step(1,showPage);
                var onPage=Step(2,"05001000000D20050A03230100000210041068")+Wait(6);
                Check(onPage.Contains(Packet(4100,items[0])) && onPage.Contains(Packet(4200,grid.ResolveIcon(items[0]))),
                    "wake request answers with current title and URL immediately");
                var settled=onReturn+onPage;
                var background=Wait(14);
                Check(Enumerable.Range(0,6).All(i=>!background.Contains(Packet(4200+i,grid.ResolveIcon(items[i]))) &&
                    !background.Contains(Packet(4100+i,items[i]))),"no delayed visible rebind");
                Check((onReturn+onPage).Contains(Toggle(4100,true)) && settled.Contains(Packet(4200,grid.ResolveIcon(items[0]))) &&
                      settled.Contains(Toggle(4200,true)) && !settled.Contains(Toggle(4100,false)),
                    "finish the first binding after wake without a second request");
                Check(!(Step(100,mainOnly)+Wait(20)).Contains(Toggle(221,true)),"confirmed page must not be pulsed again");
                Console.WriteLine("PASS "+player+" RF outage, status-only request, updated grid and no repeated navigation");
                // The handset last spoke 42 seconds ago. The first captions fit
                // inside the 45s freshness window, the final picture URLs do not.
                view=new MediaView("Browse",3);
                Step(1);Step(220,"05000900000620050300DE00");Step(42000);
                var original=items[0];items.RemoveAt(0);Publish();
                view=new MediaView("Test",1);
                var transition=Step(1)+Wait(30);
                Check(transition.Contains(Packet(4100,items[0])) &&
                    transition.Contains(Packet(4200,grid.ResolveIcon(items[0]))),
                    "RF age cutoff interrupted a started replacement");
                items.Insert(0,original);Publish();
                var cutoffRestore=Step(1)+Wait(30);
                Check(cutoffRestore.Contains(Packet(4100,original)) &&
                    cutoffRestore.Contains(Packet(4200,grid.ResolveIcon(original))) &&
                    !cutoffRestore.Contains("\u0003\0"+Toggle(221,true)),
                    "RF age cutoff blocked open-page restore or repeated the switch");
                Step(1,showPage);
                Console.WriteLine("PASS "+player+" started grid completes across RF cutoff and restores");
                // Reproduce an open grid, a long quiet interval and a new source.
                Step(75000);
                view=new MediaView("Other",3);
                Check(Step(1).Contains(Toggle(223,true)),"quiet open grid suppressed the next page");
                Step(220);
                Step(1,"05000900000620050300DE00");
                Check(!Wait(40).Contains(Toggle(223,true)),"confirmed quiet switch repeated");
                view=new MediaView("Test",1);Step(1);Wait(3);Step(1,showPage);
                // Leave this grid with valid retained artwork. A different source
                // can be active when the catalogue changes. Inspect the actual
                // order of bytes sent when following the source back to the grid.
                view=new MediaView("Other",3);Step(1);Wait(3);
                items.RemoveAt(0);Publish();
                view=new MediaView("Test",1);
                var changedEntry=Step(1)+Wait(4);
                void CheckPageFirst(string trace,string phase)
                {
                    int page=trace.IndexOf("\u0003\0"+Toggle(221,true),StringComparison.Ordinal);
                    int clear=trace.IndexOf(ProjectHost.BlankPath,StringComparison.Ordinal);
                    Check(page>=0 && clear>page,phase+" source pulse must precede grid traffic");
                }
                CheckPageFirst(changedEntry,"RF");
                ipGrid.SubpageBase=4000;ipGrid.SubpageCount=4;
                var directEntry=Direct(Master)+Direct("050009000006032205000000")+Direct()+Direct();
                CheckPageFirst(directEntry,"IP");
                Console.WriteLine("PASS "+player+" RF and IP open the source before writing the grid");
                // After all timed attempts, an old page requests a caption and
                // a graphic in the *other* configured bank, S4500 and S4600.
                var other=new TileGrid{Slot=3,SubpageBase=4400,SubpageCount=4,PageSize=6};
                endpoint.Map.Grids=new[]{grid,other};
                const string oldPage="05001000000D20050A032301000002119411F8";
                const string rightPage="05001000000D20050A03230100000210041068";
                string sourceHigh="\u0003\0"+Toggle(221,true);
                Wait(40);
                Check(!Step(1,mainOnly).Contains(sourceHigh),"status list alone restarted the exhausted pulse");
                var recoveryTrace=Step(1,oldPage)+Wait(3);
                Check(recoveryTrace.Contains(sourceHigh),"missed source did not recover on old grid request");
                Check(!(Wait(35)+Step(1,oldPage)+Wait(12)).Contains(sourceHigh),"old requests retriggered navigation");
                view=new MediaView("Off",0);Wait(5);
                view=new MediaView("Test",1);Wait(40);
                Check(!(Step(1,rightPage)+Step(1,oldPage)+Wait(10)).Contains(sourceHigh),"late correct page should cancel recovery");
                view=new MediaView("Off",0);Wait(5);
                view=new MediaView("Test",1);Wait(40);
                Step(1,"050009000006200503000000");
                Check(!(Step(1,oldPage)+Wait(10)).Contains(sourceHigh),"local action should cancel recovery");
                Console.WriteLine("PASS "+player+" one late wrong-grid correction, confirmation and local cancellation");
                view=new MediaView("Off",0);Wait(5);
                items[0]="DuringPulse";Publish();
                view=new MediaView("Test",1);
                var pulse=Step(1);
                Check(pulse.Contains(sourceHigh),"test expects an active page pulse");
                string marker=Encoding.Latin1.GetString(Convert.FromHexString("0500080000052005020316"));
                var duringPagePulse=Step(147,rightPage);
                var released=Step(70)+Wait(2);
                int bound=released.IndexOf(Packet(4200,grid.ResolveIcon(items[0])),StringComparison.Ordinal);
                Check(!duringPagePulse.Contains(marker) && bound>=0 &&
                    released.IndexOf(marker,StringComparison.Ordinal)>bound &&
                    released.IndexOf(marker,StringComparison.Ordinal)==released.LastIndexOf(marker,StringComparison.Ordinal),
                    "early list completed before page release or latest URL");
                Console.WriteLine("PASS "+player+" request during page pulse waits for current URL");
                return;
            }
            var actual=grid.ResolveIcon;
            bool waiting=sub;
            if(sub) grid.ResolveIcon=id=>waiting && id=="App05" ? "" : actual(id);
            var opened=Step(0,Master)+Step(5,Handset)+Step(5,Full)+Step(5,Lit)+Wait(41);
            if (sub)
            {
                string AskBank(int p) => Step(1,"05002400002120051E03230100000C" +
                    string.Concat(Enumerable.Range(4100+6*p,6).Concat(Enumerable.Range(4200+6*p,6)).Select(j=>j.ToString("X4"))));
                Check(!opened.Contains(Packet(4106,items[6])) && !opened.Contains(Toggle(4206,false)) &&
                    !opened.Contains(Packet(4118,items[18])), "unsolicited hidden grid preload");
                string firstHidden=AskBank(1);
                Check(firstHidden.Contains(Packet(4106,items[6])) && !firstHidden.Contains(Toggle(4212,false)),
                    "request only the hidden bank named by the handset");
                opened+=firstHidden+AskBank(2)+AskBank(3);
                Console.WriteLine("PASS "+player+" only visible joins until an explicit request");
                Check(opened.Contains(Packet(4200,grid.ResolveIcon(items[0]))) && opened.Contains(Packet(4118,items[18])) && opened.Contains(Toggle(4000,true)), "preload");
                int selectedAt=opened.IndexOf(Toggle(4000,true),StringComparison.Ordinal);
                int iconAt=opened.IndexOf(Packet(4200,grid.ResolveIcon(items[0])),StringComparison.Ordinal);
                int offscreenAt=opened.IndexOf(Packet(4106,items[6]),StringComparison.Ordinal);
                Check(selectedAt>=0 && iconAt>selectedAt && offscreenAt>selectedAt &&
                      Enumerable.Range(0,6).All(k=>{
                          int sent=opened.IndexOf(Packet(4100+k,items[k]),StringComparison.Ordinal);
                          return sent>=0 && sent<selectedAt;
                      }), "stage visible captions first, select page before offscreen captions and final artwork");
                var clearUrl="http://"+site.Host+":"+ProjectHost.ICON_PORT+ProjectHost.BlankPath;
                for(int i=0;i<24;i++)
                {
                    var erase=Packet(4200+i,clearUrl);
                    int cleared=opened.IndexOf(erase,StringComparison.Ordinal);
                    Check(cleared>=0 && (i<6 ? cleared<selectedAt : cleared>iconAt), "cold attach must clear unknown previous bitmap at "+i);
                    int hideOld = opened.IndexOf(Toggle(4200+i,false),StringComparison.Ordinal);
                    int revealNew = opened.IndexOf(Toggle(4200+i,true),StringComparison.Ordinal);
                    Check(hideOld>=0 && hideOld<cleared &&
                        (i<items.Count && i!=4 ? revealNew>opened.IndexOf(Packet(4200+i,actual(items[i])),StringComparison.Ordinal) : revealNew<0),
                        "hide retained picture until its replacement URL is assigned at "+i);
                    if(i<items.Count && i!=4)
                       Check(opened.IndexOf(Packet(4200+i,actual(items[i])),StringComparison.Ordinal)>cleared,
                           "cold attach must replace blank at "+i);
                }
                string ask5="05001000000D20050A032301010001106C106C";
                var empty5=Packet(4204,"");
                var low5=Toggle(4204,false);
                var firstRequest=Step(1,ask5)+Wait(2);
                Check(opened.Contains(low5) && opened.Contains(Toggle(4104,true)) && firstRequest.Contains(low5) &&
                       opened.Contains(Packet(4104,items[4])) && !firstRequest.Contains(Toggle(4204,true)),
                       "pending slot exposes the current caption and answers with image hidden");
                // Do not drop known neighbours or mis-size the reply when an
                // unknown image bit occurs between two assigned digitals.
                string mixed=Step(1,"05001200000F20050C0323010300001008106C1009")+Wait(1);
                Check(mixed.Contains(Toggle(4104,true)+low5+Toggle(4105,true)),
                      "mixed digital reply preserves known neighbours and hidden image");
                waiting=false; revision++;grid.SignalChange();
                string ready5=Step(1)+Wait(2);
                Check(ready5.Contains(Packet(4204,actual(items[4]))) && ready5.Contains(Toggle(4204,true)),
                      "artwork completes without a page change");
                waiting=true;revision++;grid.SignalChange();
                string delayed=Step(1)+Step(1,ask5)+Wait(2);
                Check(!delayed.Contains(low5) && !delayed.Contains(empty5) &&
                    delayed.Contains(Packet(4204,actual(items[4]))),"last good binding on transient lookup gap");
                // Capture of a full list, requesting caption visibility and both
                // serials, delivered after a list edit but before the next redraw.
                ipGrid.SubpageBase=4000; ipGrid.SubpageCount=4;
                string req="0C032205010002100410041068";
                string directAsk="05000F0000"+req, radioAsk="05001200000F2005"+req;
                foreach (string frame in new[]{directAsk,radioAsk})
                    Check(frame.Length/2 == 3 + Convert.ToInt32(frame.Substring(2,4),16), "join request frame length");
                var ipBefore=Direct(Master)+Direct("050009000006032205000000")+Direct()+Direct()+Direct()+Direct()+Direct();
                Check(ipBefore.Contains(Packet(4200,clearUrl)) && ipBefore.Contains(Packet(4200,actual(items[0]))),
                    "fresh IP connection replaces unknown retained graphics");
                Check(ipBefore.Contains(Packet(4100,items[0])),"IP baseline missing");
                waiting=false;
                Step(1,"050009000006200503004D43");
                string prevItem=items[0];
                items[0]="ChangedOffline";Publish();
                var staleIp=Direct(directAsk);
                var staleRadio=Step(100,radioAsk)+Step(1,Lit)+Wait(4);
                foreach (var wakeFrame in new[]{staleIp,staleRadio})
                {
                    int visible = wakeFrame.IndexOf(Toggle(4100,true),StringComparison.Ordinal);
                    int current = wakeFrame.IndexOf(Packet(4100,items[0]),StringComparison.Ordinal);
                    Check((visible<0 || current>=0 && current<visible) && !wakeFrame.Contains(Packet(4100,prevItem)) &&
                        (!wakeFrame.Contains(Toggle(4200,true)) || wakeFrame.Contains(Packet(4200,actual(items[0])))), "reconnect exposed retained artwork or an old label");
                }
                // Full IP refresh waits 500 ms after wake, then binds the new artwork immediately.
                var doneIp=staleIp+Direct()+Direct()+Direct()+Direct()+Direct();
                var doneRf=staleRadio+Wait(21);
                foreach(var reconnected in new[]{doneIp,doneRf})
                    Check(reconnected.Contains(Packet(4100,items[0])) && reconnected.Contains(Packet(4200,actual(items[0]))) &&
                        reconnected.Contains(Toggle(4100,true)) && !reconnected.Contains(Packet(4100,prevItem)) &&
                        !reconnected.Contains(Packet(4200,actual(prevItem))),"latest caption and artwork on reconnect "+(reconnected==doneIp?"IP":"RF")+
                        " text="+reconnected.Contains(Packet(4100,items[0]))+" image="+reconnected.Contains(Packet(4200,actual(items[0])))+
                        " visible="+reconnected.Contains(Toggle(4100,true))+" old="+reconnected.Contains(Packet(4200,actual(prevItem))));
                // A later digital-only page list must still receive an answer.
                var bits=Step(1,"05001200000F20050C0323010300000FA010041068")+Wait(2);
                Check(bits.Contains(Toggle(4000,true)+Toggle(4100,true)+Toggle(4200,true)) &&
                    !bits.Contains("https://"),"digital-only request and no serial replay");
                items[0]=prevItem;Publish();Step(1);Wait(21);
                Console.WriteLine("PASS "+player+" RF and IP list edit before join request");
                // Isolate the blank interval from image lookup, using only
                // immediately available URLs and no request from the outside.
                var savedFirst=items[0];items.RemoveAt(0);Publish();
                var startBlank=Step(1);
                var dark=Step(50,"050009000006200503004D43")+Wait(70);
                var awakeAgain=Step(1,Lit)+Wait(4);
                for(int k=0;k<6;k++)
                {
                    Check(startBlank.Contains(Packet(4200+k,"http://"+site.Host+":"+ProjectHost.ICON_PORT+ProjectHost.BlankPath))
                        && startBlank.Contains(Toggle(4200+k,false))
                        && !startBlank.Contains(Toggle(4100+k,false))
                        && startBlank.Contains(Packet(4100+k,items[k])), "occupied tile lost its caption while clearing "+k);
                    Check(!dark.Contains(Packet(4200+k,actual(items[k]))) && !dark.Contains(Toggle(4100+k,true)),
                        "sleep should defer unsolicited feedback");
                    Check(startBlank.Contains(Packet(4200+k,actual(items[k]))) && startBlank.Contains(Toggle(4200+k,true)) && !awakeAgain.Contains(Packet(4200+k,actual(savedFirst))),
                        "missing immediate image or stale wake for tile "+k);
                }
                items.Insert(0,savedFirst);Publish();Step(1);Wait(21);
                Console.WriteLine("PASS "+player+" all six URLs bound before sleep, no stale wake");
                waiting=false;
                Step(1,"050009000006200503004D43");
                items.RemoveAt(0); Publish(); Step(245000);
                var firstWakeFrames = Step(1,Lit)+Wait(24);
                for(int k=0;k<6;k++)
                    Check(firstWakeFrames.Contains(Packet(4200+k,actual(items[k]))),"ordinary wake binding "+k);
                var beforeDue=Step(800,Lit)+Step(399);
                Check(!beforeDue.Contains("https://"),"early duplicate image");
                var wakeFrames=Step(1);
                for(int k=0;k<6;k++)
                {
                    var binding=Packet(4200+k,actual(items[k]));
                    Check(wakeFrames.Contains(binding) && wakeFrames.IndexOf(binding,StringComparison.Ordinal)==wakeFrames.LastIndexOf(binding,StringComparison.Ordinal),
                        "expected one current visible image "+k);
                    Check(!wakeFrames.Contains(Packet(4100+k,items[k])) && !wakeFrames.Contains(Toggle(4200+k,true)) &&
                        !wakeFrames.Contains(Toggle(4200+k,false)), "extra caption or visibility "+k);
                }
                Check(wakeFrames.Split("https://").Length==7 && !wakeFrames.Contains(ProjectHost.BlankPath),"only visible URLs");
                Check(!(Step(1,Lit)+Wait(50)).Contains("https://"),"repeating recovery");
                Step(1,"050009000006200503004D43"); Step(1,Lit); Wait(4);
                Step(1,"050009000006200503004D43");
                Check(!Wait(35).Contains("https://"),"sleep did not cancel recovery");
                Step(1,Lit); Wait(35);
                items.Insert(0,savedFirst);Publish();Step(1);Wait(21);
                Console.WriteLine("PASS "+player+" retained wake, six current images once, sleep cancels");
                // The handset can remain lit without sending a single key or join request.
                waiting=false;grid.SignalChange();Step(1);
                Step(46000);
                items.RemoveAt(0);Publish();
                var quietChange=Step(1)+Wait(21);
                Check(quietChange.Contains(ProjectHost.BlankPath) &&
                    quietChange.Contains(Packet(4200,actual(items[0]))),
                    "lit RF endpoint ignored list change after 46 seconds of silence");
                items.Insert(0,"App01");Publish();
                var quietRestore=Step(1)+Wait(21);
                Check(quietRestore.Contains(Packet(4200,actual(items[0]))),
                    "lit RF endpoint ignored restoration");
                Console.WriteLine("PASS "+player+" quiet awake change and restore");
                Step(1,Group);
                var kept=catalog;catalog=null;grid.SignalChange();
                var unavailable=Step(1)+Wait(2);
                Check(!unavailable.Contains(ProjectHost.BlankPath) && !unavailable.Contains(low5),
                       "unavailable catalogue is not a removal");
                catalog=kept;waiting=false;revision++;grid.SignalChange();Step(1);
                Console.WriteLine("PASS "+player+" pending lookup, explicit feedback, missing catalogue and completion");
                var firstVisit=Page(true);
                Check(firstVisit.Contains(Toggle(4000,false)) && firstVisit.Contains(Toggle(4001,true)) &&
                    Enumerable.Range(6,6).All(i=>firstVisit.Contains(Packet(4200+i,actual(items[i])))) &&
                    !firstVisit.Contains(Packet(4112,items[12])),"promote current page only");
                Check(!Page(false).Contains("https://"), "retained first page");
                var nextPage=Page(true);
                Check(nextPage.Contains(Toggle(4000,false)) && nextPage.Contains(Toggle(4001,true)) && !nextPage.Contains("https://") && !nextPage.Contains("App"), "page only");
                // Two digitals, twelve serials including the current subpage.
                // The encoded list is 34 bytes, beyond the legacy 32-byte guard.
                string list = "05002800002520052203230102000C0FA1106E" +
                    string.Concat(Enumerable.Range(4106,6).Concat(Enumerable.Range(4206,6)).Select(j=>j.ToString("X4")));
                string replySub=Step(1,list)+Wait(2);
                Check(Enumerable.Range(6,6).All(j=>replySub.Contains(Packet(4100+j,items[j])) &&
                    replySub.Contains(Packet(4200+j,grid.ResolveIcon(items[j])))) &&
                    !replySub.Contains(Packet(4100,items[0])) && replySub.Split("https://").Length==7,
                    "long subpage request must return just its requested serial values");
                var single=Step(1,"05000E00000B200508032205000001106E")+Wait(2);
                Check(single.Contains(Packet(4206,grid.ResolveIcon(items[6]))) && single.Split("https://").Length==2 &&
                    !single.Contains(Packet(4106,items[6])), "single graphic request");
                // Verify the order of complete CIP frames on the gateway wire.
                var endReply=Encoding.Latin1.GetString(Convert.FromHexString("0500080000052005020316"));
                foreach(var orderedReply in new[]{replySub,single})
                {
                    int end=orderedReply.IndexOf(endReply,StringComparison.Ordinal);
                    Check(end>=0 && end==orderedReply.LastIndexOf(endReply,StringComparison.Ordinal) &&
                        end>orderedReply.LastIndexOf("https://",StringComparison.Ordinal),
                        "grid reply must precede its single 03 16 marker");
                }
                Console.WriteLine("PASS "+player+" grid reply before 03 16");
                Check(!Wait(3).Contains("https://"), "requests must not start a refresh loop");
                Console.WriteLine("PASS "+player+" long and single subpage requests");
                Check(Page(false).Contains(Toggle(4000,true)),"first page selected for displacement test");
                items.RemoveAt(2);Publish();var clear=Step(1);
                int hide=clear.IndexOf(Toggle(4202,false),StringComparison.Ordinal);
                int blank=clear.IndexOf(ProjectHost.BlankPath,StringComparison.Ordinal);
                int caption=clear.IndexOf(Packet(4102,items[2]),StringComparison.Ordinal);
                Check(hide>=0 && blank>hide && caption>blank && !clear.Contains(Toggle(4118,false)) &&
                    clear.IndexOf(Packet(4202,grid.ResolveIcon(items[2])))>caption && !clear.Contains(Toggle(4200,false)),"hide and blank displaced artwork before new captions");
                Check(!clear.Contains(Packet(4106,items[6])) && !clear.Contains(Toggle(4206,false)), "hidden joins escaped first write");
                Check(!Wait(9).Contains("https://"),"early offscreen write");
                var idleHidden=Step(200)+Wait(21);
                Check(!idleHidden.Contains("https://") && !idleHidden.Contains(ProjectHost.BlankPath) &&
                      !idleHidden.Contains(Toggle(4206,false)),"unsolicited hidden grid replacement");
                var deferredTwo=AskBank(1);
                Check(deferredTwo.Contains(Packet(4106,items[6])) && !deferredTwo.Contains(Toggle(4212,false)), "only second page due");
                var third=AskBank(2);
                Check(third.Contains(Packet(4112,items[12])) && !third.Contains(Toggle(4118,false)), "only third page due");
                var fourth=AskBank(3);
                Check(fourth.Contains(Toggle(4118,false)) && !Wait(3).Contains("https://"),"final page and no extra write");
                var shifted=clear+deferredTwo+third+fourth;
                Check(shifted.Contains(Packet(4202,grid.ResolveIcon(items[2]))) && shifted.Contains(Toggle(4202,true)) &&
                    shifted.Split("https://").Length==17 && !shifted.Contains(Toggle(4218,true)), "changed addresses only");
                items.Insert(2,"Transient");Publish();Step(1);
                items[2]="Final";Publish();var finalWrite=Step(300);
                var latestFrames=finalWrite+Wait(20);
                Check(!latestFrames.Contains("Transient") && latestFrames.Contains(Packet(4202,grid.ResolveIcon("Final"))),"obsolete binding cannot reappear");
                Publish();var unchanged=Wait(3);Check(!unchanged.Contains("https://") && !unchanged.Contains(ProjectHost.BlankPath),"same list");
                var visitLatest=Page(true);
                Check(Enumerable.Range(6,6).All(i=>visitLatest.Contains(Packet(4100+i,items[i])) &&
                       visitLatest.Contains(Packet(4200+i,actual(items[i])))) && !visitLatest.Contains("Transient"),
                    "promote latest binding after rapid edits");
                var revisit=Page(false)+Page(true)+Page(false);Check(!revisit.Contains("https://") && !revisit.Contains(ProjectHost.BlankPath),"return");
                view=new MediaView("Room Off",0);Wait(2);view=new MediaView("Test",1);
                Check(!Wait(8).Contains("https://"),"survive Main");
                var beforeMissing = grid.ResolveIcon;
                grid.ResolveIcon=id=>id=="PendingReplacement" ? "" : beforeMissing(id);
                items[1]="PendingReplacement";Publish();
                string replacedSlot=Step(1);
                Check(replacedSlot.Contains(ProjectHost.BlankPath) && replacedSlot.Contains(Packet(4101,items[1])) &&
                      !replacedSlot.Contains(Toggle(4101,false)),
                      "displaced picture must be cleared even without replacement artwork");
                var noPic=Wait(45);
                Check(replacedSlot.Contains(Toggle(4201,false)) && !noPic.Contains(Toggle(4201,true)) && !noPic.Contains(Toggle(4101,false)),
                      "pending replacement must expose the new caption");
                items.Clear();Publish();
                Check(Step(1).Contains(ProjectHost.BlankPath),"empty list really clears images");
                Console.WriteLine("PASS "+player+" explicit subpage load, page-only revisit, rebuild once and reuse");
                return;
            }
            EqualFrames("entry",opened,Direct(Master)+Direct("050009000006032205000000")+Direct()+Direct()+Direct()+Direct());
            Check(biggestBurst==12 && textSent==6, "initial RF serial burst "+biggestBurst+" caption writes "+textSent);
            var second=Page(true);
            Check(second.Contains(Url("App10")), "prime layer");
            EqualFrames("next",second,Direct("050009000006200103000D00")+Direct("050009000006200103000D80")+Direct());
            Check(biggestBurst==12 && textSent==12, "paging serial overlap");
            textSent=0;
            void Complete(string output,int from=3,bool pictures=true,bool swapped=true)
            {
                int pos = -1;
                for (int i=from; i<6; i++)
                {
                    int at = output.IndexOf(Packet(140+i,items[6+i]), StringComparison.Ordinal);
                    Check(at>pos, "caption "+i+" missing or unordered");
                    pos = at;
                }
                Check(output.Split("https://").Length==(pictures ? 7-from : 1), "image count");
                for (int i=from; i<6; i++)
                {
                    int delta = i>=3 && swapped ? 12 : 0;
                    if (pictures)
                    {
                        string value = Packet(166+delta+i,grid.ResolveIcon(items[6+i]));
                        int at = output.IndexOf(value,StringComparison.Ordinal);
                        Check(at>pos && output.LastIndexOf(value,StringComparison.Ordinal)==at, "picture order");
                        int low = output.IndexOf(Toggle(406+i,false),StringComparison.Ordinal);
                        Check(low>=0 && low<at && output.LastIndexOf(Toggle(406+delta+i,true),StringComparison.Ordinal)>at,"wrong graphic "+i);
                        pos=at;
                    }
                    else {
                        Check(output.Contains(Toggle(406+delta+i,true)), "bank visibility");
                        if (from!=0) Check(output.Contains(Toggle(418-delta+i,false)), "old layer hidden");
                    }
                }
            }
            items.Insert(9,"Inserted");Publish();
            var update = Wait(41);
            Complete(update);
            EqualFrames("insert",update,Direct()+Direct());
            Console.WriteLine("PASS "+player+" TSR-310 and TSR-302 byte-identical entry, paging and insertion");
            var high = Toggle(421,true);
            Check(update.Contains(high) && !update.Contains(Toggle(406,false)), "replace changed artwork only");
            var idle = Wait(8);
            Check(!idle.Contains(high) && !idle.Contains("https://"),"no ongoing redraw");
            Check(textSent==3 && biggestBurst==12,"three displaced captions");
            Check(!Step(1,Group).Contains("https://"),"reconnect repeated image");
            Page(false);
            Complete(Page(true),0,false);
            items.RemoveAt(9);Publish();Complete(Step(1,Group)+Wait(41),3,false,false);
            items.Insert(9,"Inserted");Publish();Complete(Wait(41),3,false);
            items.RemoveAt(9);Publish();Wait(41);
            items.RemoveRange(10,items.Count-10);Publish();
            string shorter = Wait(41);
            Check(shorter.Contains(Toggle(410,false)) && shorter.Contains(Toggle(411,false))
                && !shorter.Contains(Toggle(410,true)) && !shorter.Contains(Toggle(411,true)), "trailing tiles");
            Step(1,Group);items[9]="Temporary";Publish();Step(1);Step(210);
            items[9]="New";Publish();string latest=Wait(41);
            Check(latest.Contains(Url("New")) && latest.Contains(Toggle(409,true)), "late recycled layer");
            // More replacements than available banks. Exactly one layer per slot.
            for(int pass=0;pass<10;pass++)
            {
                // A long replay must supply the normal handset join lists
                // before the 45-second idle cutoff.
                if ((pass % 2)==0) Step(1,Group);
                items[9]="Extra"+pass;Publish();string frames=Wait(41);
                int[] highs=Enumerable.Range(0,4).Where(k=>frames.Contains(Toggle(403+6*k,true))).ToArray();
                Check(highs.Length==1 && frames.Contains(Packet(163+6*highs[0],Url(items[9]))),"layer recycling "+pass+" highs "+string.Join(",",highs));
            }
            Check(!latest.Contains(Url("Temporary")), "late old URL");
            Check(target=="", "list editing launched an app");
            // Replace a complete page twice without queuing stale feedback.
            Step(1,Group);for(int i=6;i<10;i++) items[i]="Before"+i;
            Publish(); Step(1); Step(210);
            for(int i=6;i<10;i++) items[i]="After"+i;
            Publish(); var final=Wait(41);
            Check(!final.Contains("Before") && final.Contains("After9") && biggestBurst==12,
                "queued obsolete radio data");
            Check(!Wait(10).Contains("After"),"idle grid repeated captions");
            Check(requests.Count==0, "empty full and page lists must not count");
            // Synthetic page request following two digital IDs and one analog ID.
            Step(1,"050016000013200510032301020102000100020003008C00A0");
            Step(1,"05000E00000B200508032205000001008F");
            Check(requests.Count==2 && requests[0].Contains("RF05") &&
                requests[0].EndsWith("page 0x23 list=1 bytes=16 d=2 a=1 s=2 slot=1 page=2 S140 S160 D1 D2") &&
                requests[1].EndsWith("full 0x22 list=5 bytes=8 d=0 a=0 s=1 slot=1 page=2 S143") &&
                !requests.Any(n=>n.Contains("https://") || n.Contains("After")), "serial requests "+string.Join("/",requests));
            var ids = string.Concat(Enumerable.Range(140,14).Select(i=>i.ToString("X4")));
            Step(1,"05002800002520052203230100000E"+ids);
            Step(1,"05002800002520052203230100000F"+ids);
            Check(requests.Count==3 && requests[2].EndsWith("S140 S141 S142 S143 S144 S145 S146 S147 S148 S149 S150 S151 S152 S153"),
                "long valid request or malformed list");
            // The recorded lengths include all four banks, labels, weather
            // and now playing. Rebase the join IDs onto this synthetic profile.
            Wait(42);
            int[] pageIds = Enumerable.Range(160,24).Concat(Enumerable.Range(140,6))
                .Concat(new[] {3,4,6,7,490,491,492}).ToArray();
            if (grid.RokuIcons) pageIds = pageIds.Append(551).ToArray();
            string ListPacket(int[] ids) {
                int len=6+2*ids.Length;
                return "0500"+(len+6).ToString("X2")+"0000"+(len+3).ToString("X2")+
                    "2005"+len.ToString("X2")+"0323010000"+ids.Length.ToString("X2")+
                    string.Concat(ids.Select(i=>i.ToString("X4")));
            }
            // Recover a dropped page using a serial feedback request.
            items.Insert(9,"Recovery");Publish();
            var initial = Step(1)+Wait(4);
            var repair = Step(1,ListPacket(pageIds))+Wait(40);
            int last = repair.LastIndexOf(Packet(140,items[6]),StringComparison.Ordinal);
            Check(last>=0 && initial.Split("https://").Length==3 && repair.Split("https://").Length==6,"one requested repair");
            for(int i=0;i<5;i++)
                Check(repair.Substring(last).Contains(Packet(140+i,items[6+i])) &&
                    repair.Substring(last).Contains(Packet((i==3?178:166)+i,grid.ResolveIcon(items[6+i]))),"incomplete RF repair");
            items.RemoveAt(9);Publish();Wait(41);
            var unrelated = Step(1,ListPacket(new[]{3,4,6,7})) + Wait(7);
            Check(!unrelated.Contains("After") && !unrelated.Contains("https://"),"weather caused grid refresh");
            var requested = Step(1,ListPacket(pageIds))+Wait(22);
            Check(requested.Contains(Packet(143,"After9")) && requested.Contains(Packet(169,Url("After9"))) &&
                requested.Split("https://").Length == 5, "long list must send four current URLs once");
            Check(!requested.Contains(Toggle(409,false)) && !Wait(15).Contains("https://"),"request hid or repeated artwork");
            // Real list lengths, synthetic IDs. Simulate a lost visibility pass
            // by reconstructing the screen from the requested feedback alone.
            var dIds=Enumerable.Range(130,6).Concat(Enumerable.Range(400,24)).Concat(Enumerable.Range(600,9)).ToArray();
            var aIds=new[]{1,2,3};
            string large=ListPacket(dIds.Concat(aIds).Concat(pageIds).ToArray());
            large=large.Substring(0,24)+"2703"+pageIds.Length.ToString("X2")+large.Substring(30);
            Check(large.Length/2==(grid.RokuIcons?175:173),"recorded frame shape");
            var response=Encoding.Latin1.GetBytes(Step(1,large)+Wait(2));
            int dc=0, ac=0, sc=0;
            for(int i=0;i+5<=response.Length;)
            {
                int end=i+3+response[i+1]*256+response[i+2];
                Check(end<=response.Length,"short list reply");
                int b=i+8;
                i=end;
                if (end<b+2 || response[b-2]!=32 || response[b-1]!=5) continue;
                int kind=response[b+1];
                if (kind==0)
                {
                    Check(end-b<=66,"unbounded digital reply");
                    for(int j=b+2;j<end;j+=2)
                    {
                        int join=1+response[j]+((response[j+1]&127)<<8);
                        bool highBit=(response[j+1]&128)==0;
                        bool expected=(join>=130&&join<134)||(join>=406&&join<410);
                        Check(dc<39 && join==dIds[dc++] && highBit==expected,"wrong digital reply "+join);
                    }
                }
                if (kind==20) ac+=(end-b-2)/4;
                if (kind==21) sc++;
            }
            Check(dc==39 && ac==3 && sc==12,"large feedback D/A/S "+dc+"/"+ac+"/"+sc);
            Check(!Wait(6).Contains("https://"),"unrequested replay");
            Console.WriteLine("PASS "+player+" 39 digital, three analog and current serial feedback");
            Console.WriteLine("PASS " + player + " full and page request IDs without payloads");
            Step(1,Group);
            var icon = grid.ResolveIcon;
            grid.ResolveIcon = id => id=="Pending" ? "" : icon(id);
            items[9]="Pending"; Publish();
            string displaced = Step(10)+Wait(1);
            Check(displaced.Contains("Pending") && displaced.Contains(Toggle(409,false)) && !displaced.Contains(Toggle(421,true)),"caption before artwork");
            string retry = Wait(6);
            Check(retry.Contains(Toggle(409,false)) && !retry.Contains("https://") &&
                !retry.Contains(Toggle(408,false)), "repair displaced blank without hiding neighbours");
            grid.ResolveIcon = icon; revision++; grid.SignalChange();
            var resolved=Wait(3);
            Check(resolved.Contains(Packet(181,Url("Pending"))) && resolved.Contains(Toggle(421,true)), "late URL");
            var active = Step(1,ListPacket(new[]{181}));
            Check(active.Contains(Packet(181,Url("Pending"))) && !active.Contains("After9"), "alternate-layer request");
            Check(!Step(1,ListPacket(new[]{169})).Contains("https://"), "inactive image requested");
            Check(!Wait(50).Contains(Toggle(421,false)), "delayed clear hid a new image");
            items[9]="After9"; Publish();
            var restored = Step(1);
            Check(restored.Contains(Toggle(421,false)) && restored.Contains(Toggle(409,true)) && !restored.Contains("https://"), "restore original");
            Page(false);
            Check(!Wait(10).Contains(Toggle(409,false)), "repair escaped active bank");
            Console.WriteLine("PASS "+player+" displaced object, lost hide, late icon, restore and page cancellation");
            Console.WriteLine("PASS " + player + " ordered full page insertion, deletion, shrink and rapid replacement");
            return;
        }
        if (live && !grid.RokuIcons)
        {
            grid.AppleStores = "au,gb,us";
            var resolve = grid.ResolveIcon;
            grid.ResolveIcon = id => id == "App02" ? "" : resolve(id);
            var first = Step(0,Master)+Step(5,Handset)+Step(5,Full)+Step(5,Lit)+Wait(reveal==0 ? 41 : 24);
            Check(first.Contains("App02") && first.Split("https://").Length == 6, "five Apple URLs plus fallback");
            for (int j=400;j<406;j++)
                Check(first.Contains(Toggle(j,true)) == (j!=401), "Apple visibility " + j);
            var restored = Step(100,Group)+Wait(reveal==0 ? 41 : 24);
            Check(!restored.Contains("https://") && !restored.Contains(Toggle(400,false)), "retain Apple artwork");
            ReturnToGrid();
            if (reveal == 0)
            {
                revision++; grid.SignalChange();
                var unchanged = Wait(10);
                Check(!unchanged.Contains("https://"), "irrelevant revision");
                grid.ResolveIcon = resolve;
                revision++; grid.SignalChange();
                var late = Wait(10);
                Check(late.Contains("App02.jpg") && late.Contains(Toggle(401,true)) && late.Split("https://").Length==2, "late Apple icon");
            }
            var down = Step(1,"05000C000009200506200103000D00")+Step(1,"05000C000009200506200103000D80")+Wait(reveal==0 ? 41 : 24);
            Check(down.Split("https://").Length == 7 && down.Contains(Toggle(411,true)), "second Apple page");
            return;
        }
        if (live && reveal == 0)
        {
            grid.LiveImage = _ => null;
            grid.RokuRequested = url => !url.Contains("App02") && !url.Contains("App03");
            grid.RokuPrepared = url => !url.Contains("App02") && !url.Contains("App05");
            var first = Step(0,Master)+Step(5,Handset)+Step(5,Full)+Step(5,Lit)+Wait(41);
            Check(first.Split("https://").Length == 7, "six initial URLs "+System.Text.RegularExpressions.Regex.Replace(first,@"[^a-zA-Z0-9.]+"," "));
            var settle = Wait(5); Check(!settle.Contains("https://"), "settling repeated URL"); var repair = Wait(45);
            Check(!repair.Contains("https://") && !repair.Contains(Toggle(400,true)),
                "no replay even with no GET");
            Check(!(Step(100,Full)+Wait(41)).Contains("https://"), "full list cannot restart recovery");
            grid.RokuRequested = _ => false;
            grid.RokuPrepared = _ => false;
            var next = Step(1,"05000C000009200506200103000D00")+Step(1,"05000C000009200506200103000D80")+Wait(41);
            Check(next.Split("https://").Length == 7 && !next.Contains("App02.png"), "one page then stop");
            Step(1,"05000C000009200506200103000D00");
            Step(1,"05000C000009200506200103000D80"); Wait(10);
            grid.RokuPrepared = url => !url.Contains("App16");
            view = new MediaView("Off",0);
            Check(!Wait(35).Contains("https://"), "no repair after leaving page");
            Console.WriteLine("PASS RF foreground single pass, no idle repeat, inactive and silent tiles");
            return;
        }
        if (live)
        {
            var resolve = grid.ResolveIcon;
            grid.History = new GridTrace("RF05", 1, 6, () => {});
            grid.LiveImage = _ => null;
            bool fetched = false;
            grid.RokuRequested = url => !url.Contains("App03");
            grid.RokuPrepared = url => fetched && grid.RokuRequested(url) && !url.Contains("App05");
            grid.ResolveIcon = _ => "";
            var pending = Step(0,Master)+Step(5,Handset)+Step(5,Full)+Step(5,Lit)+Wait(15);
            Check(pending.Contains("App06"), "names while waiting for first Roku lookup");
            for (int j=160;j<166;j++)
                Check(!pending.Contains(Encoding.Latin1.GetString(new byte[]{4,21,0,(byte)(j-1),3})),
                    "unresolved catalog must not wipe retained graphic");
            grid.ResolveIcon = id => id == "App02" ? "" : resolve(id);
            revision++; grid.SignalChange();
            var frames = Step(100) + Wait(7);
            Check(frames.Split("https://").Length == 6 && frames.Contains("App06.png"), "no head-of-line blocking");
            Check(!frames.Contains(Toggle(400,true)), "defer cold picture until prepared");
            fetched = true;
            frames += Wait(4);
            Check(frames.Contains(Toggle(405,true)) && !frames.Contains(Toggle(404,true)),
                "sixth picture visible before fifth download");
            for (int i=0;i<160;i++)
            {
                var chunk = Step(100);
                Check(chunk.Split("https://").Length <= 2, "paced Roku address");
                frames += chunk;
            }
            Check(frames.Split("https://").Length == 6, "each distinct live image address exactly once");
            for (int j=400;j<406;j++)
                Check(frames.Contains(Toggle(j,true)) == (j != 401 && j != 404), "independent picture " + j);
            var history = grid.History.Snapshot();
            Check(history.Contains("p1 url160") && history.Contains("p1 show400") && history.Contains("p1 mask=") &&
                !history.Contains("https://"), "numeric per-page outbound trace");
            var more = Step(5,Group)+Wait(90);
            for (int j=400;j<406;j++)
                Check(!more.Contains(Toggle(j,j == 401 || j == 404)), "no incorrect repaint for " + j);
            Check(!more.Contains("https://"), "no reloading on RF reconnect");
            // Switching pages preserves in-flight requests and completed joins.
            var requested = grid.RokuRequested;
            grid.RokuPrepared = url => requested(url) && !url.Contains("App05");
            grid.LeaveRokuPage = () => grid.RokuRequested = url => false;
            view = new MediaView("Room Off", 0);
            Wait(5);
            view = new MediaView("Test", 1);
            string early = Wait(10);
            Check(!early.Contains("https://") && early.Contains(Toggle(400,true)) &&
                early.Contains(Toggle(403,true)) && early.Contains(Toggle(405,true)) &&
                !early.Contains(Toggle(401,true)) && !early.Contains(Toggle(402,true)) &&
                !early.Contains(Toggle(404,true)), "restore completed tiles only, with no serial replay");
            var repairs = Wait(42);
            Check(!repairs.Contains("https://"), "no replay of unchanged addresses");
            grid.RokuRequested = requested;
            grid.LeaveRokuPage = null;
            ReturnToGrid();
            string setup = Step(1,"05000C000009200506200103000D00");
            Check(grid.History.Snapshot().Contains("p2 enter"), "observed Channel Down");
            Check(setup.Contains("App07") && !setup.Contains("https://"), "Channel Down sets up before refresh");
            var second = Step(1,"05000C000009200506200103000D80");
            Check(second.Contains("App07-") && !second.Contains(Toggle(406,true)), "defer second page too");
            Step(1,"05000C000009200506200103000C00");
            var back = Step(1,"05000C000009200506200103000C80")+Wait(40);
            Check(back.Contains(Toggle(400,true)) && !back.Contains("https://"), "return without replay");
            return;
        }
        var cold = Step(0,Master)+Step(5,Handset)+Step(5,Full)+Step(5,Lit)+Wait(26);
        Check(cold.Split("https://").Length==7 && cold.Contains("App06"),"initial page");
        if (grid.RokuIcons)
        {
            // Simulate a receiver that got all six URLs, only two individual
            // visibility highs and none of the first whole-page correction.
            var compact = "\r\0" + string.Concat(Enumerable.Range(400,6).Select(j => Toggle(j,true)));
            var recovery = Wait(105);
            Check(recovery.Split(compact).Length == 4, "three compact visibility retries after RF loss");
            Check(!recovery.Contains("https://") && !recovery.Contains("App"), "no graphic or caption resend");
            for (int j=400; j<406; j++)
                Check(!recovery.Contains(Toggle(j,false)), "existing picture must not blink");
            Check(!Wait(30).Contains(compact), "bounded recovery");
        }
        var page = Step(10,"05000C000009200506200103000D00") + Step(10,"05000C000009200506200103000D80");
        Check(page.Contains("App07") && page.Contains("App12"),"channel down");
        var during = Step(100,Full)+Step(100,Group)+Step(reveal-211);
        Check(!during.Contains("https://") && !during.Contains(Toggle(406,true)),"full list during pending reveal");
        Check(Step(2).Contains(Toggle(406,true)), "original reveal deadline preserved");
        Wait(10);
        foreach(var request in new[]{Master, Handset, Keypad, Full, Group})
        {
            Step(10,"050009000006200503277700");
            var output=Step(5,request)+Step(10,"050009000006200503277780")+Wait(22);
            Check(launches==0,"release across initialization");
            NoReset(output,request);
            Check(output.Contains("App07") && output.Contains("App12") && output.Contains(Toggle(411,true)),
                "current page restored after "+request);
        }
        // Full digital request for D406 and D400. Only D406 should be high.
        var reply=Step(1,"05001000000D20050A03220002000001960190");
        Check(reply.Contains("\u0005\0"+Toggle(406,true)+Toggle(400,false)),"full request answers live layer");
        var burst=string.Concat(Enumerable.Range(0,15).Select(_=>Step(150,Group)));
        NoReset(burst,"repeated join lists");
        Check(burst.Contains("App12"),"repeated reconnects must not starve caption repair");
        Wait(12);
        Check(!Wait(10).Contains("App"),"repair finished");
        revision++; grid.SignalChange();
        var changed = Step(10,Handset);
        Check(changed.Contains("App07-1") && changed.Split("https://").Length==2,"changed URL only");
        Check(Wait(18).Contains(Toggle(406,true)),"replacement revealed");

        if (grid.RokuIcons)
        {
            var next = Step(10,"05000C000009200506200103000D00") + Step(10,"05000C000009200506200103000D80");
            Check(next.Contains("App13"),"new page selected before repair");
            var recovery = Wait(120);
            for (int j=406; j<412; j++)
                Check(!recovery.Contains(Toggle(j,true)), "old page repair cancelled");
            Check(!recovery.Contains("https://"),"no stale download");
            Step(1,"05000C000009200506200103000D00");
            Step(1,"05000C000009200506200103000D80");
            var tail = Wait(30);
            Check(tail.Contains("\u0003\0"+Toggle(418,true)),"short last page reasserts the occupied tile");
            for (int j=419; j<424; j++) Check(!tail.Contains(Toggle(j,true)), "unused image stays hidden");
            view = new MediaView("Off",0);
            Check(!Wait(85).Contains(Toggle(418,true)),"room off cancels remaining repair");
            view = new MediaView("Test",1);
        }

        // A different profile must still start cold, even on the same gateway.
        var replacement = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] {
            handset with { ProfileJson = profile.Replace("Radio","Replacement") } })).Single();
        var updated = replacement.Map.Grids.Single();
        updated.ReadCatalog = grid.ReadCatalog;
        updated.ResolveIcon = grid.ResolveIcon;
        gw.Rebind(new[] { replacement });
        var reset = Step(10,Full)+Wait(24);
        Check(reset.Split("https://").Length==7 && reset.Contains("App01") && reset.Contains("App06"),
            "replacement profile starts cold");
    }
}
