// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using TouchpanelDirect.Runtime;

internal static class DynamicGridTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new Exception(message);
    }

    internal static void Run()
    {
        AppleArtworkTests.Run();
        var inventory = new Dictionary<string, Tuple<string[], string[], Func<string, bool>>>();
        var listeners = new List<TileGrid>();
        int reads = 0;
        var calls = new List<string>();
        void Publish(string player, params string[] ids)
        {
            var value = Tuple.Create(ids, ids.Select(id => "App " + id).ToArray(),
                new Func<string, bool>(id =>
                {
                    calls.Add(player + "/" + id);
                    return true;
                }));
            inventory[player] = value;
            foreach (var target in listeners.Where(g => g.Player == player)) target.SignalChange();
        }

        object Grid(int slot, string player, int offset) => new
        {
            Slot = slot, Player = player, PageSize = 2, Press = offset,
            Visible = offset + 10, Label = offset + 20, PageLabel = offset + 30,
            Next = "D" + (offset + 5), Prev = "D" + (offset + 6),
            Toggle = "D" + (offset + 7), ControlsVisible = offset + 8, AppsVisible = offset + 9,
            ImagePages = slot == 3 ? 2 : 0, ImageVisible = slot == 3 ? 400 : 0,
            AppleStores = slot == 3 ? "au,gb,us" : null,
            Graphic = offset + 40, Art = new[] { new { Id = "A", Icon = "0123456789ab" } }
        };
        var profile = JsonSerializer.Serialize(new
        {
            Name = "App selection", Version = 1, MainJoin = 215,
            Bindings = new[] { new { Input = "D1", Press = "Right" } },
            Sources = new[] { new { Slot = 1, Bank = 1, Name = "" }, new { Slot = 2, Bank = 2, Name = "Two" }, new { Slot = 3, Bank = 3, Name = "Three" } },
            Grids = new[] { Grid(1, "roku:10", 20), Grid(2, "roku:11", 70), Grid(3, "apple:12", 120) }
        });
        string Subprofile(int start,int pages) => profile.Replace("\"Player\":\"apple:12\"",
            $"\"SubpageBase\":{start},\"SubpageCount\":{pages},\"Player\":\"apple:12\"");
        var subGrid = Mapping.Load(Subprofile(5500, 3)).Grids.Single(x => x.Slot==3);
        Check(subGrid.SubpageCount==3 && subGrid.SubpageBase==5500, "Project selects its own join bank");
        foreach(var invalid in new[]{Subprofile(5500,0),Subprofile(0,3),Subprofile(5500,51),
            Subprofile(32500,3),Subprofile(215,3),Subprofile(20,3),Subprofile(1,3),
            Subprofile(5500,3).Replace("\"D1\"","\"D5801\""),
            Subprofile(5500,3).Replace("\"D25\"","\"D5801\""),
            Subprofile(5500,3).Replace("\"D76\"","\"D5501\"")})
        {
            try{Mapping.Load(invalid);throw new Exception("Accepted invalid subpage configuration");}
            catch(InvalidDataException){}
        }
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, profile);
        var spec = new { Kind = "Go", Address = "192.0.2.2", IpId = "40", Room = 101, Project = "Apps", ProfileJson = profile };
        var panel = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { spec })).Single();
        foreach (var grid in panel.Map.Grids)
        {
            listeners.Add(grid);
            grid.ReadCatalog = () => { reads++; return inventory.TryGetValue(grid.Player, out var list) ? list : null; };
        }
        using var stream = new MemoryStream();
        int slot = 1;
        bool routed = true;
        var now = DateTime.UnixEpoch;
        var session = new CipSession(stream, _ => { }, site, panel)
        {
            UtcNow = () => now,
            GridSelected = (_, g) => routed && g.Slot == slot
        };

        string Step(params byte[] input)
        {
            stream.SetLength(0);
            if (input.Length > 0)
            {
                stream.Write(input);
                stream.Position = 0;
                session.ReadAsync().GetAwaiter().GetResult();
            }
            session.Update("", true, false, false, slot);
            session.FlushAsync().GetAwaiter().GetResult();
            now = now.AddSeconds(1);
            return Encoding.Latin1.GetString(stream.ToArray(), input.Length, (int)stream.Length - input.Length);
        }
        string Tap(int join)
        {
            var down = Step(5,0,6,0,0,3,0,(byte)(join - 1),0);
            return down + Step(5,0,6,0,0,3,0,(byte)(join - 1),128);
        }

        Publish("roku:10", "A", "B", "C");
        Publish("roku:11", "D");
        Publish("apple:12", "com.example.video", "App\u00a0Store");
        var first = Step(5,0,5,0,0,2,3,0) + Step();
        Check(first.Contains("App A") && first.Contains("0123456789ab.png") && first.Contains("1 / 2"), "Label and artwork");
        Tap(27);
        Tap(20);
        Check(calls.Count == 0 && !Tap(25).Contains("App C"), "Hidden grid is inert");
        Check(!Tap(27).Contains(".png"), "Returning from keypad retains unchanged graphic");
        Check(Tap(25).Contains("App C"), "Next page");
        Tap(21);
        Tap(20);
        Check(calls.SequenceEqual(new[] { "roku:10/C" }), "Short page");
        Publish("roku:10", "Z");
        Check(Tap(20).Contains("App Z") && calls.Count == 1, "Stale tap rejected and page clamped after removal");
        Tap(20);
        Publish("roku:10", "Z", "New");
        Check(Step().Contains("App New"), "Live install");
        int baseline = reads;
        for (int i = 0; i < 1000; i++) Step();
        Check(reads == baseline, "Idle writers must not sample app lists");
        slot = 2;
        Check((Step() + Step()).Contains("App D"), "Second Roku in same room");
        Tap(20);
        Tap(70);
        slot = 3;
        Check((Step() + Step()).Contains("App Store"), "Nonbreaking space in a player label");
        routed = false;
        Tap(120);
        routed = true;
        Tap(120);
        Check(calls.SequenceEqual(new[] { "roku:10/C", "roku:10/Z", "roku:11/D", "apple:12/com.example.video" }), "Per-player ID dispatch");
        var apple = panel.Map.Grids[2];
        int revision = 0;
        apple.ResolveIcon = id => revision == 0 ? "" : "https://test.invalid/" + id + ".jpg";
        apple.IconRevision = () => revision;
        Publish("apple:12", "old", "keep", "third", "fourth", "overflow");
        Check(!Step().Contains(".jpg"), "Pending artwork");
        revision++; apple.SignalChange();
        Check(Step().Contains("old.jpg"), "Late artwork");
        Check(Tap(125).Contains("third.jpg") && !Tap(126).Contains(".jpg"), "Retained first page");
        Check(!Tap(125).Contains(".jpg") && Tap(125).Contains("overflow.jpg"), "Retained second page and overflow");
        Check(Tap(126).Contains("fourth.jpg") && !Tap(126).Contains(".jpg"), "Page after overflow");
        Publish("apple:12", "added", "keep");
        var replacement = Step();
        Check(replacement.Contains("added.jpg") && !replacement.Contains("keep.jpg"), "Only changed image joins sent");
        apple.LabelSize = 14;
        apple.ImageRevealMs = 1500;
        Publish("apple:12", "fresh", "keep");
        var fresh = Step();
        Check(fresh.Contains("fresh.jpg") && fresh.Contains("size=\"14\""), "Replaced graphic and small caption");
        Check(!Step().Contains(".jpg"), "No URL resend before reveal");
        var revealed = Step();
        Check(!revealed.Contains(".jpg") && revealed.Contains("\u0003\0\u008f\u0001"), "No download on reveal");
        Check(!Tap(125).Contains(".jpg"), "Last page remains warm");
        // Reuse the layered IP fixture with a live Roku resolver.
        apple.RokuIcons = true;
        apple.ImageRevealMs = 800;
        apple.ResolveIcon = id => "http://test.invalid/roku-" + id + ".png";
        bool slowDone = false;
        apple.RokuPrepared = u => u.EndsWith("-fast.png") || slowDone;
        apple.RokuRequested = u => !u.EndsWith("-cached.png");
        const string showA = "\u0003\0\u008f\u0001", showB = "\u0003\0\u0090\u0001";
        Publish("apple:12", "slow", "fast");
        var ipFirst = Step();
        Check(ipFirst.Contains("-slow.png") && ipFirst.Contains("-fast.png"), "Start both IP downloads");
        var early = Step();
        Check(!early.Contains(showA) && early.Contains(showB) && !early.Contains(".png"), "Only completed tile reveals");
        slowDone = true;
        Check(!Step().Contains(showA), "Allow background decode after slow write");
        var late = Step();
        Check(late.Contains(showA) && !late.Contains(showB) && !late.Contains(".png"), "Late completion only flips visibility");
        Check(!Step().Contains(showA), "No repeat show");
        slowDone = false;
        Publish("apple:12", "aborted", "cached");
        Step();
        var cached = Step();
        Check(!cached.Contains(showA) && !cached.Contains(showB), "Cached no-GET tile independent of abandoned request");
        int shows = 0, retainedShows = 0;
        for (int tick = 0; tick < 16; tick++)
        {
            var frame = Step();
            if (frame.Contains(showA)) shows++;
            if (frame.Contains(showB)) retainedShows++;
            Check(!frame.Contains(".png"), "No IP retry");
        }
        Check(shows == 0 && retainedShows == 1, "No late show for abandoned transfer, retained tile independent");
        Publish("apple:12", "slow");
        Step();
        Publish("apple:12");
        Step();
        slowDone = true;
        Check(!Step().Contains(showA) && !Step().Contains(showA), "No stale reveal after removal");
        apple.ImageRevealMs = 0;
        Publish("apple:12", "foreground");
        var bind = Step();
        Check(bind.Contains(showA) && bind.Contains("-foreground.png"), "Foreground binds once");
        slot = 0; Step(); Step();
        slot = 3;
        var again = Step() + Step();
        Check(!again.Contains(".png") && !again.Contains(showA) && !again.Contains("\u0003\0\u008f\u0081"), "Foreground return has no URL or visibility writes");
        inventory.Remove("apple:12"); apple.SignalChange();
        Check(Step().Contains("Apps unavailable"), "Disconnected");
        Tap(120);
        Check(calls.Count == 4, "Offline tap");
        // Preloaded projects use an absolute tile join independent of image visibility.
        apple.SubpageBase = subGrid.SubpageBase;
        apple.SubpageCount = subGrid.SubpageCount;
        apple.ImageRevealMs = 1400;
        Publish("apple:12", "first", "second", "third");
        var initialClear = Step();
        Check(initialClear.Contains(ProjectHost.BlankPath) && initialClear.IndexOf("-first.png")>initialClear.IndexOf(ProjectHost.BlankPath), "Clear retained project artwork on first attachment");
        Check(!initialClear.Contains("-third.png"),"defer hidden page");
        var initialPages = initialClear+Step()+Step();
        Check(initialPages.Contains("-first.png") && !initialPages.Contains("-third.png"), "No hidden URL on the timer");
        Check(Tap(125).Contains("-third.png") && !Tap(126).Contains(".png"),"Visit a new page then return with no URL rewrite");
        {
            var wall = new { Kind="Touchpanel",Address="192.0.2.8",IpId="41",Room=101,ProfileJson=Subprofile(5500,3) };
            var specWall=PanelSpec.LoadPlatform(site,JsonSerializer.Serialize(new[]{wall})).Single();
            var bank=specWall.Map.Grids.Single(g=>g.Slot==3);
            bank.ReadCatalog=apple.ReadCatalog;
            bank.ResolveIcon=apple.ResolveIcon;
            using var output=new MemoryStream();
            var wallSession=new CipSession(output,_=>{},site,specWall){UtcNow=()=>now};
            string Tick(bool request=false, int key=0)
            {
                output.SetLength(0);
                if(request || key!=0)
                {
                    output.Write(request ? new byte[]{5,0,5,0,0,2,3,0x17}
                        : new byte[]{5,0,6,0,0,3,0,(byte)(Math.Abs(key)-1),(byte)(key>0?0:128)});
                    output.Position=0;
                    wallSession.ReadAsync().GetAwaiter().GetResult();
                }
                wallSession.Update("",true,false,false,3);
                wallSession.FlushAsync().GetAwaiter().GetResult();
                now=now.AddSeconds(1);
                return Encoding.Latin1.GetString(output.ToArray());
            }
            var init=Tick(true)+Tick()+Tick()+Tick()+Tick()+Tick();
            Check(init.Contains("-first.png"),"Initial wall binding");
            Check(!init.Contains("-third.png"),"Wall waits for paging");
            var page2=Tick(key:125)+Tick(key:-125);
            Check(page2.Contains("-third.png"),"Wall supplies page two on demand");
            Check(!(Tick(key:126)+Tick(key:-126)).Contains(".png"),"Wall returns to existing page");
            var repeat=Tick(true)+Tick();
            Check(repeat.Contains("-first.png") && repeat.Contains("-second.png") && repeat.Contains("-third.png") && repeat.Split(ProjectHost.BlankPath).Length-1==bank.Capacity*2-3,
                "Wall refresh must answer without clearing known artwork");
            Check(!Tick().Contains(".png"),"Wall refresh must finish");
            Publish("apple:12","another","second","third");
            bank.SignalChange();
            var change=Tick(true)+Tick();
            Check(change.Contains(ProjectHost.BlankPath) && !change.Contains("-first.png"),
                "Concurrent catalogue change wins over the wall refresh");
            var finishedWall=Tick(true)+Tick(true)+Tick(true)+Tick(true)+Tick();
            Check(finishedWall.Contains("-another.png") && !finishedWall.Contains("-first.png"),
                "Frequent requests do not postpone completion");
            Publish("apple:12","first","second","third");
            Step();
            Console.WriteLine("PASS wall full feedback during initial load, steady state and replacement");
        }
        void Touch(int index)
        {
            int bit = apple.SubpageBase + 300 + index - 1;
            Step(5,0,6,0,0,3,0,(byte)bit,(byte)(bit>>8));
            Step(5,0,6,0,0,3,0,(byte)bit,(byte)((bit>>8)|128));
        }
        Touch(2);
        Check(calls.Count == 4, "No launch from hidden page");
        Touch(0);
        Check(calls.Last() == "apple:12/first", "Subpage launch by ID");
        Publish("apple:12", "new", "first", "second", "third");
        var swapNow=Step();
        Check(swapNow.Contains(ProjectHost.BlankPath) && swapNow.IndexOf("-new.png")>swapNow.IndexOf(ProjectHost.BlankPath), "Clear then bind immediately");
        // The simulated clock advances by a second after Step. Tap just
        // after the URL write, before the ordinary page-entry guard elapses.
        now=now.AddMilliseconds(-990);
        Touch(0);
        Check(calls.Count==5,"Suppress a press during the replacement frame");
        Touch(0);
        Check(calls.Last() == "apple:12/new", "Reassigned press by ID");
        Publish("apple:12","new","first","second","third","fourth","fifth","sixth","seventh");
        Step();Step();Step();Step();Step();
        Tap(125);Tap(125);
        var crossed=Tap(125);
        Check(crossed.Contains(ProjectHost.BlankPath) && crossed.Contains("-sixth.png"),"Overflow rebinds immediately");
        now=now.AddMilliseconds(-1990);
        Touch(0);
        Check(calls.Count==6,"No launch from an old bank");
        Touch(0);
        Check(calls.Last()=="apple:12/sixth","Overflow uses the absolute app ID");
        Publish("apple:12","other");
        Step();Step();Step();Step();Step();
        Touch(1);
        Check(calls.Count==7,"Shrinking the list disables the old slot");
        Touch(0);
        Check(calls.Last()=="apple:12/other","Shrink clamps the active page and uses the current ID");
        calls.RemoveRange(4,calls.Count-4);
        apple.SubpageBase = apple.SubpageCount = 0;
        // The physical binding and this digital button both dispatch Main.
        var homeProfile = profile.Replace("\"Right\"", "\"Main\"").Replace("\"Slot\":3,\"Bank\"", "\"PageJoin\":65,\"Slot\":3,\"Bank\"")
            .Replace("\"MainJoin\":215", "\"MainJoin\":215,\"HomeFollowsSource\":true");
        var homeSite = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, homeProfile);
        var homePanel = PanelSpec.LoadPlatform(homeSite, JsonSerializer.Serialize(new[] { spec with { ProfileJson = homeProfile } })).Single();
        session = new CipSession(stream, _ => { }, homeSite, homePanel) { UtcNow = () => now };
        Step(5,0,5,0,0,2,3,0);
        Step();
        Tap(65);
        Step();
        Check(Tap(1).Contains("\u0003\0@\0"), "Home returns to the selected source");
        slot = 0;
        Step();
        Step();
        Check(Tap(1).Contains("\u0003\0\u00d6\0"), "Home with no route");
        Console.WriteLine("PASS Home follows the live source and returns to Main when idle");
        Console.WriteLine("PASS two Rokus in one room, Apple TV, install, removal, stale press, source change, offline and paging");
        // Replay a touchscreen down, backlight-on notification and up from an RF handset.
        var handset = new { Kind = "TSR-302", Address = "192.0.2.10", IpId = "38", RfId = "05", Room = 101, ProfileJson = profile };
        var endpoint = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { handset })).Single();
        var rfGrid = endpoint.Map.Grids[2];
        listeners.Add(rfGrid);
        rfGrid.ReadCatalog = () => inventory[rfGrid.Player];
        rfGrid.ResolveIcon = id => "https://test.invalid/" + id + ".jpg";
        rfGrid.ImageRevealMs = 300;
        Publish("apple:12", "alpha", "bravo", "charlie");
        var gw = CipSession.ForGateway(stream, _ => { }, new[] { endpoint });
        gw.RemoteActive = _ => true;
        gw.GridSelected = (_, g) => g == rfGrid;
        gw.UtcNow = () => now;
        var view = new MediaView("Test", 3);
        string Radio(int ms, int key = 0, bool down = false, byte kind = 39)
        {
            now = now.AddMilliseconds(ms);
            stream.SetLength(0);
            if (key != 0)
            {
                stream.Write(new byte[] {5,0,9,0,0,6,32,5,3,kind,(byte)(key-1),(byte)(((key-1)>>8)|(down?0:128))});
                stream.Position = 0;
                gw.ReadAsync().GetAwaiter().GetResult();
            }
            gw.UpdateRemote(5, view, false);
            gw.FlushAsync().GetAwaiter().GetResult();
            return Encoding.Latin1.GetString(stream.ToArray());
        }
        calls.Clear();
        Radio(10,17230,false,0);
        var firstPage = Radio(600) + Radio(500) + Radio(500);
        Check(firstPage.Contains("App bravo"),"RF grid ready");
        // A quiet handset is not evidence of an empty image cache.
        Radio(1000);
        Radio(100,121,true);
        var resume = Radio(36000,17230,false,0) + Radio(600,121);
        Check(!resume.Contains(".jpg") && !resume.Contains("\u0003\0\u008f\u0081"),
            "RF silence must not hide or reload a retained logo");
        Check(resume.Contains("App alpha") && Radio(200).Contains("App bravo"),
            "Returning RF handset receives current labels");
        Check(calls.Count == 0, "RF silence cancels a pending press");
        Radio(50,121,true);
        Radio(16,17230,false,0);
        Radio(48,121);
        Check(calls.Count == 0, "Screen wake must not launch an RF app");
        Radio(800,121,true);
        Radio(80,121);
        Check(calls.SequenceEqual(new[]{"apple:12/bravo"}),"Normal RF tap");
        Radio(600,121,true);
        var partial = Radio(30,125,true) + Radio(30,125) + Radio(40,121);
        // Lose the first burst. The repair contains only the current page,
        // including the hidden layers and the unused slot on the partial page.
        const string lastLayer = "\u000d\0\u0081\0\u008f\u0081\u0091\u0001\u0082\u0080\u0090\u0081\u0092\u0081";
        var repair = Radio(500) + Radio(500) + Radio(500);
        Check(repair.Contains(lastLayer) && repair.Contains("App charlie") && !repair.Contains(".jpg")
            && !repair.Contains("App bravo") && !Radio(500).Contains(lastLayer),"RF partial page repair");
        Check(partial.Contains("App charlie") && partial.Contains("\u000d\0\u0081\0\u008f\u0081\u0091\u0081\u0082\u0080\u0090\u0081\u0092\u0081"),"RF final slot hides caption and old picture");
        Radio(500,121,true);
        Radio(90,121);
        Check(calls.Count == 1, "RF page change and unused tile must not launch apps");
        string Flip(int join) => Radio(50,join,true) + Radio(50,join);
        const string firstLayer = "\u000d\0\u0081\0\u008f\u0001\u0091\u0081\u0082\0\u0090\u0001\u0092\u0081";
        var flips = Flip(126) + Flip(125) + Flip(126);
        var settled = Radio(500) + Radio(200) + Radio(200);
        Check(!flips.Contains(".jpg") && !settled.Contains(".jpg") && settled.Contains(firstLayer)
            && settled.Contains("App alpha") && settled.Contains("App bravo") && !settled.Contains("App charlie")
            && !settled.Contains(lastLayer), "Rapid RF paging repairs only the final page without requesting images");
        var quiet = Radio(500) + Radio(5000);
        Check(!quiet.Contains("App ") && !quiet.Contains(firstLayer), "RF repair must finish");
        Radio(500,120,true);
        Radio(90,120);
        Check(calls.SequenceEqual(new[]{"apple:12/bravo","apple:12/alpha"}), "Press matches repaired caption");
        RadioReconnectTests.Run();
        // The slot remains usable by name while its artwork is missing.
        rfGrid.ResolveIcon = id => id == "alpha" ? "" : "https://test.invalid/" + id + ".jpg";
        Publish("apple:12", "alpha", "bravo");
        Radio(500);
        var noImage = Radio(500);
        Check(noImage.Contains("\u000d\0\u0081\0\u008f\u0081\u0091\u0081") && noImage.Contains("App alpha"),
            "Missing logo leaves its caption visible without a stale image");

        // Four banks of six. Return from the fourth to the third before
        // the final bank's downloads would have been revealed.
        var large = JsonSerializer.Serialize(new
        {
            Name = "Layered grid", Version = 1, MainJoin = 215,
            Bindings = new[] { new { Input = "D1", Press = "Right" } },
            Sources = new[] { new { Slot = 1, Bank = 1, Name = "" }, new { Slot = 2, Bank = 2, Name = "Two" }, new { Slot = 3, Bank = 3, Name = "Three" } },
            Grids = new[] { new { Slot = 3, Player = "apple:12", PageSize = 6, Press = 120,
                Visible = 130, Label = 140, Graphic = 160, ImagePages = 4, ImageVisible = 400,
                Next = "D126", Prev = "D127", AppleStores = "au,gb,us" } }
        });
        endpoint = PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { handset with { ProfileJson = large } })).Single();
        rfGrid = endpoint.Map.Grids.Single();
        listeners.Add(rfGrid);
        rfGrid.ReadCatalog = () => inventory[rfGrid.Player];
        rfGrid.ResolveIcon = id => "https://test.invalid/" + id + ".jpg";
        rfGrid.ImageRevealMs = 1400;
        Publish("apple:12", Enumerable.Range(1,24).Select(i => i.ToString("D2")).ToArray());
        gw = CipSession.ForGateway(stream, _ => { }, new[] { endpoint });
        gw.RemoteActive = _ => true;
        gw.GridSelected = (_, g) => g == rfGrid;
        gw.UtcNow = () => now;
        Radio(10,17230,false,0);
        Radio(600);
        Check(Radio(500).Contains("App 01"), "Six-slot grid ready");
        Check(Flip(126).Contains("App 07") && Flip(126).Contains("App 13"), "Reach page three");
        // Allow all six paced third-page addresses to go out before leaving.
        for (int tick = 0; tick < 10; tick++) Radio(200);
        Check(Flip(126).Contains("App 19") && Flip(127).Contains("App 13"), "Page four and back");
        var final = string.Concat(Enumerable.Range(0,15).Select(_ => Radio(200)));
        Check(!final.Contains(".jpg") && !final.Contains("App 19"), "No stale fourth-page repair");
        var bits = new List<byte> {61,0};
        for (int i = 0; i < 6; i++)
        {
            Check(final.Contains("App " + (13+i)), "Current six captions");
            bits.Add((byte)(129+i));
            bits.Add(0);
            for (int bank = 0; bank < 4; bank++)
            {
                bits.Add((byte)(143+bank*6+i));
                bits.Add((byte)(bank == 2 ? 1 : 129));
            }
        }
        Check(final.Contains(Encoding.Latin1.GetString(bits.ToArray())), "Only page three images visible");
        Console.WriteLine("PASS RF idle, wake, normal click, rapid paging, retained logos and partial page repair");
    }
}
