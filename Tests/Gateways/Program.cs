// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TouchpanelDirect.Runtime;
using TouchpanelDirect;

internal static class Program
{
    private const string PROFILE = """
        {"Version":1,"Name":"Handset","MainJoin":215,"StatusJoin":11,
         "Bindings":[{"Input":"D1","Press":"Right"},{"Input":"K1","Press":"Left"}]}
        """;

    private static Installation Site(int id) => new Installation("192.0.2.1", id,
        "Room " + id, "Player", 0, null, null, PROFILE);

    private static PanelSpec Remote(int id, string address, string ip, string rf, string profile = PROFILE)
    {
        var remote = new { Kind = "TSR-302", Address = address, IpId = ip,
            RfId = rf, Room = id, ProfileJson = profile };
        return PanelSpec.LoadPlatform(Site(id), JsonSerializer.Serialize(new[] { remote })).Single();
    }

    private static void Check(bool result, string message)
    {
        if (!result)
            throw new Exception(message);
    }

    private static byte[] Frame(TcpClient client)
    {
        var stream = client.GetStream();
        var header = new byte[3];
        stream.ReadExactly(header);
        var packet = new byte[3 + 256 * header[1] + header[2]];
        header.CopyTo(packet, 0);
        stream.ReadExactly(packet.AsSpan(3));
        return packet;
    }

    private static void Send(TcpClient client, params byte[] bytes) => client.GetStream().Write(bytes);

    private static void Until(TcpClient client, Func<byte[], bool> found)
    {
        for (int i = 0; i < 100; i++)
            if (found(Frame(client)))
                return;
        throw new Exception("Expected CIP reply missing");
    }

    private static void Barrier(TcpClient client)
    {
        Send(client, 13, 0, 2, 0, 0);
        Until(client, frame => frame[0] == 14);
    }

    private static void TestGateways()
    {
        var devices = new[]
        {
            Remote(101, "192.0.2.34", "35", "05"),
            Remote(102, "192.0.2.34", "35", "06"),
            Remote(102, "192.0.2.36", "37", "05")
        };
        PanelSpec.ValidatePlatform(devices);
        var notes = new ConcurrentQueue<string>();
        var events = new ConcurrentQueue<string>();
        var peers = new ConcurrentDictionary<int, string>();
        var views = devices.Select(p => p.Room).Distinct().ToDictionary(id => id,
            id => new MediaView("Status" + id, 1));
        using var hub = new PanelHub(notes.Enqueue, p => views[p.Room], () => null,
            (connection, id, down, action) =>
            {
                if (down)
                    events.Enqueue(connection.Spec.Prefix + ":" + connection.Spec.Room + ":" + action);
                return action;
            }, IPAddress.Loopback, 0, 0, ep => peers[ep.Port]);
        using var history = new InputHistory((_, _) => { });
        hub.Capture = _ => history;
        hub.Configure(devices);

        TcpClient Open(PanelSpec peer)
        {
            var client = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0));
            peers[((IPEndPoint)client.Client.LocalEndPoint).Port] = peer.Address;
            client.ReceiveTimeout = 3000;
            client.NoDelay = true;
            client.Connect(IPAddress.Loopback, hub.BoundPort);
            Until(client, packet => packet[0] == 15);
            var request = new byte[14];
            request[0] = 10;
            request[2] = 11;
            request[4] = (byte)peer.Id;
            Send(client, request);
            Until(client, packet => packet[0] == 2);
            return client;
        }

        try
        {
            using var first = Open(devices[0]);
            using var second = Open(devices[2]);
            void Tap(TcpClient client, byte rf) => Send(client, 5,0,9,0,0,6,32,rf,3,0,0,0);
            Tap(first, 5);
            Tap(first, 5);
            Tap(first, 7);
            Send(first, 5,0,12,0,0,9,32,6,6,32,1,3,0,0,0);
            Tap(second, 5);
            Tap(second, 6);
            void Status(TcpClient client, int rf, int room) => Until(client, packet =>
            {
                string text = Encoding.ASCII.GetString(packet);
                if (!text.Contains("Status"))
                    return false;
                Check(packet[7] == rf && text.Contains("Status" + room), "Incorrect RF feedback " + text);
                return true;
            });
            Status(first, 5, 101);
            Status(first, 6, 102);
            Status(second, 5, 102);
            Barrier(first);
            Barrier(second);
            string[] expected = ["IP35/RF05:101:Right", "IP35/RF06:102:Left", "IP37/RF05:102:Right"];
            Check(events.Order().SequenceEqual(expected), string.Join(", ", events));
            Check(hub.Summary().Split("GatewayOnline").Length == 4, hub.Summary());
            using (var wrong = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                peers[((IPEndPoint)wrong.Client.LocalEndPoint).Port] = devices[0].Address;
                wrong.ReceiveTimeout = 3000;
                wrong.Connect(IPAddress.Loopback, hub.BoundPort);
                Until(wrong, packet => packet[0] == 15);
                Send(wrong, 10,0,11,0,0x37,0,0,0,0,0,0,0,0,0);
                Check(wrong.GetStream().ReadByte() == -1, "Wrong IP ID was accepted");
                Barrier(first);
            }
            using var renewed = Open(devices[0]);
            Tap(renewed, 5);
            Barrier(renewed);
            Barrier(second);
            Check(events.Count == 4 && events.Last() == expected[0], "Reconnect");
            var lines = history.Snapshot().Split('\n');
            Check(lines.Length == 5 && lines.Count(line => line.StartsWith("IP35/RF05 ")) == 3 &&
                lines.Count(line => line.StartsWith("IP37/RF05 ")) == 1 &&
                lines.Single(line => line.StartsWith("IP35/RF06 ")).EndsWith("K1+ pass Left") &&
                lines.Count(line => line.EndsWith("D1+ duplicate")) == 1,
                "Gateway history leaked or was reset on reconnect");
            var replacement = Remote(101, "192.0.2.34", "35", "05", PROFILE.Replace("Right","Down"));
            var sibling = devices[1];
            var other = devices[2];
            var before = hub.Summary();
            void Release(TcpClient c, byte rf) => Send(c, 5,0,9,0,0,6,32,rf,3,0,0,128);
            void Press(TcpClient c, byte rf) { Release(c, rf); Tap(c, rf); Barrier(c); }
            hub.Configure(new[] { sibling, replacement, other });
            // A down spanning the edit is still held. It cannot trigger the new action.
            Tap(renewed, 5);
            Barrier(renewed);
            Check(events.Count == 4, "Held key mapped twice");
            Press(renewed, 5);
            Check(events.Last() == "IP35/RF05:101:Down", "Revised handset mapping");
            Press(renewed, 6);
            Check(events.Last() == "IP35/RF06:102:Right", "Gateway sibling lost");
            Press(second, 5);
            Check(events.Last() == expected[2], "Other gateway lost");
            hub.Configure(new[] { sibling, other });
            Press(renewed, 5);
            Check(events.Count == 7, "Removed handset still dispatches");
            Press(renewed, 6);
            hub.Configure(devices);
            Press(renewed, 5);
            Check(events.Count == 9 && events.Last() == expected[0] && hub.Summary() == before,
                "Gateway restarted or rollback failed: " + hub.Summary());

            PanelSpec Panel(string action)
            {
                var panel = new { Kind = "Touchpanel", Address = "192.0.2.40", IpId = "39",
                    Room = 101, ProfileJson = PROFILE.Replace("Right", action) };
                return PanelSpec.LoadPlatform(Site(101), JsonSerializer.Serialize(new[] { panel })).Single();
            }
            var wide = Panel("Right");
            hub.Configure(devices.Append(wide).ToArray());
            using var screen = Open(wide);
            Send(screen, 5,0,5,0,0,2,3,0);
            Barrier(screen);
            var baseline = hub.Summary();
            for (int i = 0; i < 20; i++)
            {
                string action = i % 2 == 0 ? "Down" : "Right";
                hub.Configure(devices.Append(Panel(action)).ToArray());
                Send(screen, 5,0,6,0,0,3,0,0,0, 5,0,6,0,0,3,0,0,128);
                Barrier(screen);
                Check(events.Last() == "IP39:101:" + action, "Touchpanel edit " + i);
                Press(renewed, 6);
                Press(second, 5);
            }
            Check(events.Count == 69 && hub.Summary() == baseline, "Unexpected socket reset or lost input");
            hub.Configure(devices);
            Press(renewed, 6);
            Press(second, 5);
            Check(events.Count == 71 && hub.Summary().Contains("restarted 1"), hub.Summary());
            Console.WriteLine("PASS live IP edits, gateway member edits/removal, held key, concurrent peers and rollback");
            Console.WriteLine("PASS two loopback gateways, reused RF ID, two rooms, nested keys, status, unknown ID, duplicate and reconnect");
        }
        catch
        {
            Console.WriteLine(string.Join("\n", notes.TakeLast(24)));
            throw;
        }
    }

    private static async Task TestMedia()
    {
        var rooms = Enumerable.Range(101, 9).Select(id => new RoomMedia(Site(id), "", "", _ => {})).ToArray();
        var calls = new ConcurrentQueue<string>();
        bool full = true;
        int missing = 0;
        Task<object> Fake(string path, bool post, string key, Type type, CancellationToken token)
        {
            calls.Enqueue(path);
            if (path == "login")
                return Task.FromResult<object>(new RoomMedia.LoginResult { authKey = "fake" });
            Check(key == "fake", "Shared session");
            if (post)
                return Task.FromResult<object>(new RoomMedia.Result { status = "success" });
            Check(path == "mediarooms", "Unexpected detail read");
            return Task.FromResult<object>(new RoomMedia.Rooms
            {
                mediaRooms = rooms.Where(r => r.Site.RoomId != missing).Select(r => new RoomMedia.Room
                {
                    id = r.Site.RoomId, currentPowerState = "Off", currentSourceId = 0,
                    availableSources = full ? [new RoomMedia.Source { id = r.Site.RoomId + 100, sourceName = "Player" }] : null
                }).ToArray()
            });
        }
        using var coordinator = new MediaCoordinator(rooms, Fake);
        await coordinator.RefreshAsync(CancellationToken.None);
        Check(calls.SequenceEqual(new[] { "login", "mediarooms" }) && rooms.All(r => r.SourceFor(1) > 0), "Aggregate");
        full = false;
        rooms[0].SelectSource();
        rooms[8].SelectSource();
        await coordinator.RefreshAsync(CancellationToken.None);
        Check(calls.Count == 5 && calls.Last() == "mediarooms" && calls.Any(p => p.StartsWith("mediarooms/101/"))
            && calls.Any(p => p.StartsWith("mediarooms/109/")), "Command readback " + string.Join(" ", calls));
        missing = 104;
        await coordinator.RefreshAsync(CancellationToken.None);
        Check(rooms.Count(r => r.SourceFor(1) > 0) == 8 && rooms[3].SourceFor(1) == 0, "Missing room isolation");
        full = true;
        missing = 0;
        var worker = coordinator.Start();
        try
        {
            Check(SpinWait.SpinUntil(() => rooms[3].SourceFor(1) > 0, 1000), "Recovery");
            await Task.Delay(100);
            var count = calls.Count;
            rooms[5].SelectSource();
            Check(SpinWait.SpinUntil(() => calls.Count >= count + 2, 1200), "Immediate wake");
            Check(calls.Skip(count).First().StartsWith("mediarooms/106/") && calls.Last() == "mediarooms", "Immediate readback");
        }
        finally
        {
            coordinator.Dispose();
            await worker.WaitAsync(TimeSpan.FromSeconds(2));
            foreach (var room in rooms)
                room.Dispose();
        }
        Console.WriteLine("PASS nine rooms, single login and aggregate read, commands, cached sources, isolated failure, immediate wake and shutdown");
    }

    private static async Task TestAbbreviatedRooms()
    {
        using var first = new RoomMedia(Site(101), "", "", _ => {});
        using var other = new RoomMedia(Site(102), "", "", _ => {});
        int reads = 0;
        int posts = 0;
        bool missingSelection = false;
        Task<object> Fake(string path, bool post, string key, Type type, CancellationToken token)
        {
            if (path == "login")
                return Task.FromResult<object>(new RoomMedia.LoginResult { authKey = "fake" });
            if (post)
            {
                posts++;
                throw new TimeoutException();
            }
            bool detail = path != "mediarooms";
            if (detail)
                reads++;
            var ids = detail ? new[] { int.Parse(path.Split('/')[1]) } : new[] {101,102};
            return Task.FromResult<object>(new RoomMedia.Rooms
            {
                mediaRooms = ids.Select(id => new RoomMedia.Room
                {
                    id = id, currentPowerState = "On",
                    currentSourceId = missingSelection && !detail && id == 101 ? null : id + 100,
                    availableSources = detail ? [new RoomMedia.Source { id = id + 100, sourceName = "Player" }] : null
                }).ToArray()
            });
        }

        using var reader = new MediaCoordinator([first, other], Fake);
        await reader.RefreshAsync(CancellationToken.None);
        Check(reads == 2 && first.ActiveSlot == 1 && other.ActiveSlot == 1, "Initial detail read");
        first.PowerOff();
        await reader.RefreshAsync(CancellationToken.None);
        await reader.RefreshAsync(CancellationToken.None);
        Check(posts == 1 && reads == 2 && first.ActiveSlot == 1, "Timeout readback and no replay");
        missingSelection = true;
        await reader.RefreshAsync(CancellationToken.None);
        Check(reads == 3 && first.ActiveSlot == 1, "Targeted fallback");
        Console.WriteLine("PASS abbreviated list, cached source IDs, missing selection fallback and no replay on timeout");
    }

    private static void TestMediaFeedback()
    {
        var profile = """
            {"Version":1,"Name":"Media","MainJoin":215,"Bindings":[{"Input":"D1","Press":"Right"}],
            "Players":[{"Slot":1,"Source":"Player","IconIds":["12"],"Outputs":[
             {"Field":"Media.Title","Join":"S1"},{"Field":"Media.Icon","Join":"S2"},
             {"Field":"Media.Progress","Join":"A1"},{"Field":"Media.Available","Join":"D5"}]}],
            "Grids":[{"Slot":1,"FirstEvent":1,"Icons":["aabbccddeeff"],"Press":12,"Visible":14,"Graphic":18,"PageSize":1}]}
            """;
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, profile);
        PanelSpec Endpoint(string project, string id, string ip, string json)
        {
            var panel = new { Kind = "Go", Address = ip, IpId = id, Room = 101, Project = project, ProfileJson = json };
            return PanelSpec.LoadPlatform(site, JsonSerializer.Serialize(new[] { panel })).Single();
        }
        var one = Endpoint("Project1", "40", "192.0.2.2", profile);
        var two = Endpoint("Project2", "41", "192.0.2.3", profile);
        PanelSpec.ValidatePlatform([one, two]);
        void Reject(Action invalid)
        {
            try { invalid(); }
            catch (System.IO.InvalidDataException) { return; }
            throw new Exception("Invalid profile accepted");
        }
        var entrance = Mapping.Load(System.IO.File.ReadAllText("docs/examples/Entrance.json"));
        var custom = Mapping.Load(System.IO.File.ReadAllText("docs/examples/Entrance.json"));
        if (RoomMedia.NeedsMedia(custom) || !RoomMedia.NeedsMedia(Mapping.Load(PROFILE)))
            throw new Exception("Incorrect room media classification");
        using (var independent = new RoomMedia(Site(101), "", "", _ => {}, RoomMedia.NeedsMedia(custom)))
        {
            if (independent.UsesMedia || independent.Status != "Room 101 ready" || independent.View.PageSlot != 0)
                throw new Exception("Custom-only panel requires independent status");
        }
        custom.Bindings[0].When = "Active";
        if (!RoomMedia.NeedsMedia(custom))
            throw new Exception("Active custom binding still needs source feedback");
        custom.Bindings[0].When = "Always";
        custom.Bindings[0].Release = "PowerOff";
        if (!RoomMedia.NeedsMedia(custom))
            throw new Exception("Release action requires media");
        Console.WriteLine("PASS custom room ready without media, active and release command dependencies");
        foreach (bool active in new[] { false, true })
        {
            foreach (int number in new[] { 1, 2 })
            {
                string input = "D" + (400 + number);
                string expected = "Custom" + number;
                string action = entrance.Resolve(input, true, active);
                if (entrance.Route(action, active ? 1 : 0) != expected ||
                    entrance.Resolve(input, false, active) != null)
                {
                    throw new Exception("Entrance profile must dispatch once without routing media");
                }
            }
        }
        Console.WriteLine("PASS documented entrance profile, both custom actions, room on and off");
        const string diagnostic = """{"Version":1,"Name":"Go connection test","StatusJoin":1,"Bindings":[{"Input":"D1","Press":"Local.ConnectionTest"},{"Input":"D2","Press":"Local.ResetTest"}]}""";
        Reject(() => Endpoint("Trial", "42", "192.0.2.4", diagnostic.Replace("Local.ResetTest", "Right")));
        var testPanel = Endpoint("Trial", "42", "192.0.2.4", diagnostic);
        using var stream = new System.IO.MemoryStream();
        var session = new CipSession(stream, _ => { }, site, testPanel);
        session.Mapped = (_, _, _, _) => throw new Exception("Unexpected room command from Go test");
        string Receive(params byte[] bytes)
        {
            stream.SetLength(0);
            stream.Write(bytes);
            stream.Position = 0;
            session.ReadAsync().GetAwaiter().GetResult();
            session.Update("Must stay isolated", true, true, true, 1);
            session.FlushAsync().GetAwaiter().GetResult();
            var reply = Encoding.ASCII.GetString(stream.ToArray(), bytes.Length, (int)stream.Length - bytes.Length);
            Check(!reply.Contains("Must stay isolated"), "Room feedback leaked");
            return reply;
        }
        Check(Receive(5,0,8,0,0,5,32,1,2,3,0).Contains("Trial"), "Go project selection");
        Check(Receive(5,0,5,0,0,2,3,0).Contains("Home connected"), "Connection label");
        Check(Receive(5,0,6,0,0,3,0,0,0).Contains("received  /  1"), "Test press");
        Check(Receive(5,0,6,0,0,3,39,0,0).Contains("received  /  1"), "Repeat press");
        Receive(5,0,6,0,0,3,0,0,128);
        Check(Receive(5,0,6,0,0,3,0,0,0).Contains("received  /  2"), "Second press");
        Check(Receive(5,0,6,0,0,3,0,1,0).Contains("Counter reset"), "Counter reset");
        Check(Receive(5,0,6,0,0,3,0,22,0).Length == 0, "Ignore unrelated joins");
        Console.WriteLine("PASS isolated Go connection test, counting, hold and reset");
        Reject(() => Endpoint("../file", "42", "192.0.2.4", profile));
        Reject(() => Endpoint("Project3", "42", "192.0.2.4", profile.Replace("D5", "D12")));
        Reject(() => PanelSpec.ValidatePlatform([one, Endpoint("Project3", "42", "192.0.2.4",
            profile.Replace("\"12\"", "\"15\""))]));
        using var feed = new PlaybackFeed(["Player"]);
        var sample = new MediaFeedback.Playback { Source = "Player", State = "Playing", AppId = "12",
            Title = "Show", Duration = 120, Elapsed = 30 };
        const int start = int.MaxValue - 1000;
        Check(feed.Accept(sample.Encode(), start), "valid sample");
        feed.Configure(["Player", "New"]);
        Check(feed.Read("Player", start)?.Title == "Show", "Retained playback sample");
        sample.Source = "New";
        Check(feed.Accept(sample.Encode(), start), "Added playback source");
        feed.Configure(["Player"]);
        Check(feed.Read("New", start) == null && !feed.Accept(sample.Encode(), start), "Removed playback source");
        sample.Source = "Foreign";
        Check(!feed.Accept(sample.Encode(), start) && !feed.Accept([0,1],start), "reject unexpected input");
        var playback = one.Map.ForPlayer(1);
        var frame = playback.Render(feed.Read("Player", unchecked(start+7999)), site.Host);
        Check(frame.Value("A1")==25 && frame.Value("D5")==1 && frame.Values["S1"]=="Show" &&
            frame.Values["S2"]=="http://192.0.2.1:49482/aabbccddeeff.png", "Playback grid");
        var cleared = playback.Render(feed.Read("Player", unchecked(start+8000)), site.Host);
        Check(cleared.Value("D5")==0 && cleared.Value("A1")==0, "Expired playback");
        Console.WriteLine("PASS Go names, grid overlap, conflicting IDs, metadata, progress, icon, expiry and tick wrap");
    }

    private static async Task TestInputHistory()
    {
        var published = new ConcurrentQueue<string>();
        using var history = new InputHistory((_, text) => published.Enqueue(text));
        var start = DateTime.UnixEpoch;
        var remote = Remote(100, "192.0.2.34", "35", "05");
        var profile = PROFILE.Replace("K1\",\"Press\":\"Left", "K1\",\"Press\":\"Mute\",\"When\":\"Active");
        var item = new { Kind = "TSR-310", Address = "192.0.2.6", IpId = "42", Room = 100, ProfileJson = profile };
        var direct = PanelSpec.LoadPlatform(Site(100), JsonSerializer.Serialize(new[] { item })).Single();
        byte[] Edge(int key, bool down) => [5, 0, 9, 0, 0, 6, 32, 1, 3, 0, (byte)(key - 1), (byte)(down ? 0 : 128)];
        var frames = new[] { Edge(1, false), Edge(1, true), Edge(1, true), Edge(1, true),
            Edge(1, false), Edge(1, true), Edge(1, false), Edge(2, true) };
        using var bytes = new System.IO.MemoryStream(frames.SelectMany(frame => frame).ToArray());
        int time = 0;
        var cip = new CipSession(bytes, _ => { }, direct.Site, direct)
        {
            UtcNow = () => start.AddMilliseconds(time),
            Capture = _ => history,
            IsActive = () => time >= 2000,
            Mapped = (_, _, _, action) => action
        };
        foreach (var value in new[] { 0, 10, 54, 2055, 2120, 2300, 2400, 2500 })
        {
            time = value;
            cip.ReadAsync().GetAwaiter().GetResult();
        }

        string[] expected = ["K1- orphan", "K1+ pass Inactive", "K1+ duplicate", "K1+ stale hold Mute",
            "K1- pass unbound", "K1+ pass Mute", "K1- pass unbound", "K2+ pass unbound"];
        var lines = history.Snapshot().Split('\n');
        Check(lines.Length == expected.Length && lines[2].StartsWith("IP42 1970-01-01 00:00:00.054Z ") &&
            lines.Select((line, i) => line.EndsWith(expected[i])).All(ok => ok), history.Snapshot());

        direct.Map.VolumeRepeat = true;
        direct.Map.Bindings.Single(binding => binding.Input == "K1").Press = "VolumeUpPressed";
        using var held = new System.IO.MemoryStream(Enumerable.Repeat(Edge(1, true), 3).SelectMany(frame => frame).ToArray());
        var volume = new CipSession(held, _ => { }, direct.Site, direct)
        {
            UtcNow = () => start.AddMilliseconds(time),
            Capture = _ => history,
            IsActive = () => true,
            Mapped = (_, _, _, action) => action
        };
        foreach (var value in new[] { 3000, 3100, 3380 })
        {
            time = value;
            volume.ReadAsync().GetAwaiter().GetResult();
        }
        Check(history.Snapshot().EndsWith("K1+ hold repeat VolumeUpPressed"), "Real hold repeat");

        for (int i = 0; i < 100; i++)
            history.Record(remote.Prefix, start.AddMilliseconds(i), "K15", true, "pass", "controlMute #" + i);
        var latest = history.Snapshot().Split('\n');
        Check(latest.Count(line => line.StartsWith("IP42 ")) == 11 &&
            latest.Count(line => line.StartsWith("IP35/RF05 ")) == InputHistory.CAPACITY &&
            latest[0].EndsWith("#76") && latest[23].EndsWith("#99"), "Per-remote rollover");
        for (int i = 0; i < 60 && published.IsEmpty; i++)
            await Task.Delay(50);
        Check(published.Count == 1 && published.Single() == history.Snapshot(), "Expected one coalesced publication");
        history.Dispose();
        history.Record(remote.Prefix, start, "K15", true, "pass", "controlMute");
        Check(history.Snapshot() == "", "Disabled capture");
        Console.WriteLine("PASS direct remote, orphan, inactive, duplicate, stale, hold, 24 per endpoint and batched readback");
    }

    private static async Task Main()
    {
        {
            var warmed = new TaskCompletionSource<ThreadPriority>(TaskCreationOptions.RunContinuationsAsynchronously);
            int completions = 0;
            TouchpanelDirect.Runtime.RokuArtwork.Warmed = priority => {
                Interlocked.Increment(ref completions);
                warmed.TrySetResult(priority);
            };
            TouchpanelDirect.Runtime.RokuArtwork.WarmOnStartup();
            TouchpanelDirect.Runtime.RokuArtwork.WarmOnStartup();
            if (await warmed.Task.WaitAsync(TimeSpan.FromSeconds(15)) != ThreadPriority.BelowNormal || completions != 1)
                throw new Exception("Warm-up failed");
            TouchpanelDirect.Runtime.RokuArtwork.Warmed = null;
            Console.WriteLine("PASS startup WebP conversion once on below-normal background worker");
        }
        await StartupMuteTests.Run();
        await TestInputHistory();
        TestMediaFeedback();
        await IconGridTests.Run();
        await RokuFormatTests.Run();
        DynamicGridTests.Run();
        await AsyncCipTests.Run();
        TestGateways();
        await TestMedia();
        await TestAbbreviatedRooms();
    }
}
