// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TouchpanelDirect.Runtime;
using TouchpanelDirect;

internal static class StartupMuteTests
{
    private const string PROFILE = """
        {"Version":1,"Name":"Audio","MainJoin":215,
         "Sources":[{"Slot":1,"Bank":1},{"Name":"Two","Slot":2,"Bank":2}],
         "Bindings":[{"Input":"D431","Press":"Mute","When":"Active"},{"Input":"K15","Press":"Mute"}]}
        """;

    private static void Expect(bool pass, string why)
    {
        if (!pass)
            throw new Exception(why);
    }

    internal static async Task Run()
    {
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null, PROFILE);
        int now = int.MaxValue - 1200;
        using var media = new RoomMedia(site, "", "", _ => {}) { Tick = () => now };
        bool connected = true;
        bool fail = false;
        int requests = 0;
        int events = 0;
        int reads = 0;
        var history = new List<string>();
        var room = new RoomMedia.Room
        {
            id = 101,
            availableSources = [new() { id = 201, sourceName = "Player" }, new() { id = 202, sourceName = "Two" }]
        };
        Task<object> Fake(string route, bool post, string key, Type type, CancellationToken ct)
        {
            if (route == "login")
                return Task.FromResult<object>(new RoomMedia.LoginResult { authKey = "session" });
            if (post)
            {
                if (route == "mediarooms/101/mute")
                {
                    requests++;
                    if (fail)
                        throw new TimeoutException();
                }
                else
                    Expect(route is "mediarooms/101/selectsource/201" or "mediarooms/101/selectsource/202" or
                        "mediarooms/101/power/off", "Unexpected POST");
                return Task.FromResult<object>(new RoomMedia.Result { status = "success" });
            }
            Expect(route == "mediarooms", "Extra read");
            reads++;
            return Task.FromResult<object>(new RoomMedia.Rooms { mediaRooms = [room] });
        }

        using var coordinator = new MediaCoordinator([media], Fake);
        string Press() => media.HoldMute(site.Map, () => connected, () => "room101/controlMute #" + ++events, history.Add);
        async Task Read(string power = "on", int source = 201, string mute = "unmuted")
        {
            room.currentPowerState = power;
            room.currentSourceId = source;
            room.currentMuteState = mute;
            int before = reads;
            await coordinator.RefreshAsync(CancellationToken.None);
            Expect(reads == before + 1, "One shared read per pass");
        }
        async Task Start()
        {
            await Read("off", 0);
            media.SelectSource();
            Expect(Press() == "startup Mute pending", "Startup intent");
        }

        await Read("off", 0);
        Expect(Press() == null, "Ordinary off");
        await Read();
        Expect(Press() == null, "Ordinary on");
        media.SelectSource(2);
        await Read("on", 202);
        Expect(Press() == null, "Warm change");
        await Start();
        Expect(Press() == "startup Mute already pending", "Repeated press");
        await Read("off", 0);
        await Read("on", 201, null);
        Expect(requests == 0, "Missing feedback");
        await Read();
        Expect(events == 1 && requests == 0, "First valid feedback must raise event immediately");
        await Read();
        Expect(events == 1 && requests == 0, "Rapid refresh");
        now += 2000;
        await Read();
        Expect(events == 1 && requests == 1, "Discrete recovery across tick rollover");
        await Read(mute: "muted");
        now += 2000;
        await Read();
        Expect(requests == 1 && events == 1 && Press() == null && history.Contains("mute confirmed"), "External unmute respected");
        await Start();
        await Read(mute: "muted");
        now += 2000;
        await Read(mute: "muted");
        now += StartupMute.EXPIRE_MS;
        await Read(mute: "muted");
        await Read();
        Expect(requests == 1 && events == 1 && history.Contains("already muted"), "Never invert mute");
        await Read("off", 0);
        media.SelectSource();
        await Read(mute: "muted");
        Expect(Press() == "startup Mute pending", "Ignore standby carryover");
        for (int i = 0; i < 4; i++)
        {
            now += 2000;
            await Read(mute: "muted");
        }
        Expect(events == 1 && requests == 1, "Never toggle against standby mute");
        await Read();
        Expect(events == 2 && requests == 1, "One programmed event on unmuted");
        await Read(mute: "muted");
        await Start();
        await Read(mute: "muted");
        now += 2000;
        Expect(Press() == null, "Later intentional press supersedes unsent intent");
        await Read();
        Expect(events == 2 && requests == 1, "Do not remute after new intent");
        await Start();
        int wake = now;
        int firstEvent = events;
        int previousRequests = requests;
        for (int seconds = 0; seconds <= 30; seconds += 2)
        {
            now = unchecked(wake + seconds * 1000);
            int before = requests;
            await Read();
            bool due = seconds is 2 or 4 or 8 or 12 or 16 or 20 or 24 or 28;
            Expect(requests == before + (due ? 1 : 0), "Retry schedule " + seconds);
        }
        // Expiry takes precedence over the retry cap on a normal cadence.
        Expect(requests == previousRequests + 8 && events == firstEvent + 1 &&
            history[history.Count - 1] == "expired", "30 second deadline");

        // Extra refreshes can exhaust the request budget before the deadline.
        await Start();
        wake = now;
        previousRequests = requests;
        firstEvent = events;
        for (int elapsed = 0; elapsed <= 27000; elapsed += 250)
        {
            now = unchecked(wake + elapsed);
            await Read();
        }
        Expect(requests == previousRequests + 8 && events == firstEvent + 1 &&
            history[history.Count - 1] == "mute unconfirmed", "Bounded attempts");

        // A delayed display can first accept mute on the 28 s refresh.
        await Start();
        wake = now;
        firstEvent = events;
        previousRequests = requests;
        for (int elapsed = 0; elapsed <= 28000; elapsed += 2000)
        {
            now = unchecked(wake + elapsed);
            await Read();
        }
        now = unchecked(wake + 30000);
        await Read(mute: "muted");
        Expect(requests == previousRequests + 8 && events == firstEvent + 1 &&
            history[history.Count - 1] == "mute confirmed", "Last retry confirmed at deadline");

        // A serial display ignores mute until 14.87 s. Simulate unrelated
        // room commands causing extra refreshes and tick rollover during wake.
        now = int.MaxValue - 11000;
        await Start();
        wake = now;
        firstEvent = events;
        int accepted = 0;
        for (int elapsed = 0; elapsed < StartupMute.EXPIRE_MS; elapsed += 250)
        {
            now = unchecked(wake + elapsed);
            int before = requests;
            await Read(mute: accepted != 0 ? "muted" : "unmuted");
            if (requests != before && elapsed >= 14870)
                accepted++;
        }
        Expect(accepted == 1 && events == firstEvent + 1, "Recover once after delayed serial readiness");
        previousRequests = requests;
        await Read();
        Expect(requests == previousRequests && Press() == null, "Respect unmute after slow recovery");

        await Start();
        await Read();
        now += 16000;
        previousRequests = requests;
        await Read();
        await Read();
        Expect(requests == previousRequests + 1, "No catch-up burst");
        now += 14000;
        await Read();
        Expect(requests == previousRequests + 1 && history.Contains("expired"), "Hard deadline");

        await Start();
        await Read(mute: "muted");
        now += 28400;
        firstEvent = events;
        await Read();
        Expect(events == firstEvent + 1, "Late first event");
        now += 2100;
        await Read(mute: "muted");
        Expect(history[history.Count - 1] == "mute confirmed", "Readback past dispatch deadline");
        await Read();
        Expect(requests == previousRequests + 1, "No late command after confirmation");

        await Read("off", 0);
        media.SelectSource();
        await Read();
        now += 16000;
        Expect(Press() == null, "Do not extend normal startup button interception");

        await Start();
        firstEvent = events;
        await Read("off", 0);
        now += 16000;
        await Read();
        Expect(events == firstEvent + 1, "Delayed source feedback");
        now += 2000;
        await Read(mute: "muted");

        await Start();
        await Read();
        now += 27000;
        media.PowerOff();
        previousRequests = requests;
        await Read();
        Expect(requests == previousRequests, "Stop late recovery when powered off");

        foreach (var mode in new[] { "off", "external", "change", "other", "lost", "unavailable", "failure",
            "volume", "expired", "disconnect", "timeout", "dispose" })
        {
            await Start();
            fail = mode == "timeout";
            await Read();
            if (fail)
            {
                now += 2000;
                await Read();
            }
            fail = false;
            var prior = requests;
            int eventCount = events;
            switch (mode)
            {
                case "off": media.PowerOff(); break;
                case "external": await Read("off", 0); break;
                case "change": media.SelectSource(2); break;
                case "other": await Read("on", 202); break;
                case "lost": await Read("on", 0); break;
                case "unavailable": media.Unavailable(new TimeoutException()); break;
                case "failure": media.CommandError(new TimeoutException()); break;
                case "volume": media.CancelMute(); break;
                case "expired": now += StartupMute.EXPIRE_MS; break;
                case "disconnect": connected = false; break;
                case "dispose": media.Dispose(); break;
            }
            now += 2000;
            await Read();
            connected = true;
            now += 2000;
            await Read();
            Expect(requests == prior && events == eventCount, "Stale request after " + mode);
        }
        Console.WriteLine("PASS feedback-driven Mute, single programmed event, immediate, bounded, no extra reads, external unmute, cancellation");
    }
}