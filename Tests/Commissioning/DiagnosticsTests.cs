// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Crestron.DeviceDrivers.EntityModel;
using TouchpanelDirect;

internal static class DiagnosticsTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        // No media, weather or project service. Only loopback CIP is needed.
        const string PROFILE = """
            {"Version":1,"Name":"Buttons","Sources":[{"Slot":1,"Bank":0}],
             "Bindings":[{"Input":"K15","Press":"Custom1"}]}
            """;
        var panels = new[] { "05", "06" }.Select(rf => new
        {
            Kind = "TSR-302", Room = 101, Address = "127.0.0.1", IpId = "35", RfId = rf, ProfileJson = PROFILE
        });
        var setup = JsonSerializer.Serialize(new
        {
            Host = "127.0.0.2", Certificate = new string('A', 64),
            Rooms = new[] { new { Location = 101, Label = "Office", Source = "Test", Panels = JsonSerializer.Serialize(panels) } }
        });
        var logger = new HostLog { AllowDebug = false };
        using var platform = new Platform(new DriverControllerCreationArgs("offline", AppContext.BaseDirectory, logger, null));
        var settings = new Dictionary<string, string>
        {
            ["RoomMap"] = "101:102",
            ["PanelSetup"] = setup,
            ["WebToken"] = "dummy"
        };

        void Apply(string? enabled)
        {
            if (enabled != null)
                settings["EnableDiagnostics"] = enabled;
            platform.Configuration.GetFirstConfigurationStep();
            platform.Configuration.ApplyConfiguration(settings);
            Check(platform.Online && platform.PanelStatus.Contains("IP35/RF05"), "Configuration " + platform.PanelStatus);
        }

        Apply(null);
        var room = (Room)platform.SubControllers.Single().Entity;
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        room.EventRaised += (_, e) => events.Enqueue(e.Event.EventId);
        using var client = new TcpClient { ReceiveTimeout = 3000, NoDelay = true };
        client.Connect(IPAddress.Loopback, 49483);
        var stream = client.GetStream();
        void Until(int op)
        {
            var header = new byte[3];
            for (int i = 0; i < 50; i++)
            {
                stream.ReadExactly(header);
                stream.ReadExactly(new byte[256 * header[1] + header[2]]);
                if (header[0] == op)
                    return;
            }
            throw new InvalidOperationException("Missing CIP response");
        }
        void Tap(byte rf)
        {
            foreach (byte flag in new byte[] { 0, 0, 128 })
                stream.Write(new byte[] { 5, 0, 12, 0, 0, 9, 32, rf, 6, 32, 1, 3, 0, 14, flag });

            stream.Write(new byte[] { 13, 0, 2, 0, 0 });
            Until(14);
        }

        Until(15);
        stream.Write(new byte[] { 10, 0, 11, 0, 0x35, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        Until(2);
        Tap(5);
        Check(events.Count == 1 && room.RecentInputs == "" && !platform.PanelStatus.Contains("K15"),
            "Default logging or dispatch " + platform.PanelStatus);
        Apply("true");
        Tap(5);
        Tap(6);
        for (int i = 0; i < 60 && !room.RecentInputs.Contains("RF06"); i++)
            await Task.Delay(50);

        string text = room.RecentInputs;
        Check(text.Split('\n').Length == 6 && text.Contains("K15+ pass room101/controlCustom1 #2") &&
            text.Contains("K15+ duplicate") && text.Contains("K15- pass unbound") &&
            text.Contains("room101/controlCustom1 #3") && !text.Contains("dummy") && !text.Contains("127."),
            "Input history " + text);
        Tap(5);
        Apply("false");
        Tap(6);
        await Task.Delay(750);
        Check(room.RecentInputs == "" && !platform.PanelStatus.Contains("K15") &&
            !platform.PanelStatus.Contains(" hello ") && platform.PanelStatus.Contains("GatewayOnline"),
            "Pending history survived disable");
        Apply("true");
        Check(room.RecentInputs == "Waiting for input", "History crossed capture windows");
        Check(platform.Configuration.GetAllConfigurationValues().ConfigurationSettings["EnableDiagnostics"]
            .Equals("true", StringComparison.OrdinalIgnoreCase), "Saved diagnostic option");

        // Exercise both host log levels with the same packaged root and no physical endpoint.
        void DebugConnection(bool allow)
        {
            logger.AllowDebug = allow;
            using var next = new TcpClient { ReceiveTimeout = 3000, NoDelay = true };
            next.Connect(IPAddress.Loopback, 49483);
            stream = next.GetStream();
            Until(15);
            stream.Write(new byte[] { 10, 0, 11, 0, 0x35, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            Until(2);
            stream.Write(new byte[] { 13, 0, 2, 0, 0 });
            Until(14);
            Check(logger.DebugMessages.Any(text => text.EndsWith(" connected")) == allow, "SDK debug gate");
            next.Close();
            Check(SpinWait.SpinUntil(() => platform.PanelStatus.Contains("IP35/RF05 Waiting"), 3000), "Disconnected" + platform.PanelStatus);
        }

        logger.DebugMessages.Clear();
        DebugConnection(false);
        DebugConnection(true);
        Check(logger.DebugMessages.All(line => !line.Contains("K15") && !line.Contains("127.")), "Private log details");
        Apply("false");
        Check(events.Count == 5 && events.All(e => e == "controlCustom1"), "Events changed during capture");
        Console.WriteLine("PASS packaged SDK platform, live toggle on one loopback session, event IDs, clearing and pending update");
    }
}
