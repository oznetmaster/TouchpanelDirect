// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TouchpanelDirect.Setup;

internal sealed record PanelCheck(string State,string Phase,string? Serial,string? Firmware,string? Stamp,string? Link);
internal enum PanelOperation { Review, Load, Verify }
internal sealed record DisplayItem(string Name, long Length, bool File, long Stamp);

internal interface IPanelSession : IDisposable
{
    Task Connect(CancellationToken token);
    Task<string> Query(string command, CancellationToken token);
    Task Dispatch(string command, CancellationToken token);
    Task<DisplayItem[]> Display(CancellationToken token);
    Task<string> Digest(string path, CancellationToken token);
    Task Stage(string path, Stream data, CancellationToken token);
}

internal static class PanelTransfer
{
    internal static async Task<PanelCheck> Run(IPanelSession panel, PanelOperation mode, string folder,
        string host, string ipId, PanelArchive? expected, PanelCheck? hardware = null, PanelArchive? incoming = null)
    {
        using var session = panel;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        string phase = "identity";
        string? serial = null, firmware = null, stamp = null, link = null;
        PanelCheck Result(string state) => new(state, phase, serial, firmware, stamp, link);
        static void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException();
        }

        var model = (incoming ?? expected)?.Model;
        async Task<string> Route(bool blank)
        {
            var port = "49483";
            if (blank)
            {
                var answer = await panel.Query("CIPPORT", token);
                var match = Regex.Match(answer, @"(?im)^\s*Current CIP port\s*=\s*(41794|49483)\s*$");
                Check(match.Success);
                port = match.Groups[1].Value;
            }
            var table = await panel.Query("IPTABLE", token);
            var rows = Regex.Match(table, @"(?is)\A\s*(?:IPTABLE\s+)?IP Table:\s+CIP_ID\s+Type\s+Status\s+DevID\s+Port\s+IP Address/SiteName\s+RoomId\s*(.*?)\s*"
                + Regex.Escape(model!) + @">\s*\z");
            Check(rows.Success);
            string row = rows.Groups[1].Value.Trim();
            if (blank && row.Length == 0) return "empty-" + port;
            string status = blank ? "(?:ONLINE|OFFLINE)" : "ONLINE";
            Check(port == "49483" && Regex.IsMatch(row, @"(?i)\A" + ipId + @"[ \t]+Gway[ \t]+" + status +
                @"[ \t]+49483[ \t]+" + Regex.Escape(host) + @"\z"));
            return "assigned-49483";
        }

        async Task<string?> Display(bool blank)
        {
            var items = await panel.Display(token);
            Check(!items.Any(x => x.Name.EndsWith(".vtz", StringComparison.OrdinalIgnoreCase)));
            if (blank)
            {
                Check(items.Length == 0 || items is [{ File: true, Length: 0 }] &&
                    items[0].Name.Equals("user.hash", StringComparison.OrdinalIgnoreCase));
                return null;
            }
            var manifest = items.Single(x => x.Name.Equals("~.Manifest.dat", StringComparison.OrdinalIgnoreCase));
            Check(manifest.File && manifest.Stamp > DateTime.UnixEpoch.Ticks);
            return manifest.Stamp.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        try
        {
            Check(model is "TSW-760" or "TSW-560P");
            Check(Regex.IsMatch(ipId, @"\A[0-9a-fA-F]{2}\z"));
            if (expected == null)
                Check(IPAddress.TryParse(host, out var ip) && ip.GetAddressBytes().Length == 4 && ip.ToString() == host);
            if (mode == PanelOperation.Load)
                Check(hardware?.Serial != null && incoming?.Model == model && (expected == null || expected.Model == model));
            phase = "connection";
            await panel.Connect(token);
            phase = "identity";
            var identity = Regex.Match(await panel.Query("ver", token), @"(?im)^\s*" + Regex.Escape(model!) +
                @"\s+\[v([\d.]+)[^\r\n#]+#([A-F0-9]+)\]");
            Check(identity.Success);
            firmware = identity.Groups[1].Value;
            serial = identity.Groups[2].Value;
            Check(hardware == null || hardware.Serial == serial && hardware.Firmware == firmware);
            if (expected == null)
            {
                phase = "blank";
                await Display(true);
                phase = "link";
                link = await Route(true);
                if (mode == PanelOperation.Load) Check(link == hardware!.Link);
            }
            else
            {
                phase = "route";
                await Route(false);
                phase = "display";
                stamp = await Display(false);
                if (mode == PanelOperation.Verify) Check(stamp != hardware?.Stamp);
                if (mode == PanelOperation.Load) Check(stamp == hardware!.Stamp);
                phase = "project";
                var info = await panel.Query("PROJECTINFO", token);
                Check(Regex.IsMatch(info, @"(?im)^Panel=" + Regex.Escape(model!) + @"\s*$"));
                Check(Regex.IsMatch(info, @"(?im)^VTZ=" + Regex.Escape(expected.Project) + @"\.vtz\s*$"));
                foreach (var entry in expected.Entries)
                {
                    phase = "content " + entry.Path;
                    Check(await panel.Digest(entry.Path, token) == entry.Hash);
                }
            }
            if (mode != PanelOperation.Load) return Result("ok");

            phase = "archive";
            using var file = File.OpenRead(Path.Combine(folder, "incoming.vtz"));
            Check(file.Length <= PanelArchive.MaxBytes &&
                Convert.ToHexString(await SHA256.HashDataAsync(file, token)) == incoming!.Hash);
            file.Position = 0;
            if (expected == null)
            {
                phase = "blank";
                await Display(true);
                phase = "link";
                Check(await Route(true) == link);
                phase = "commission";
                if (link == "empty-41794")
                {
                    await panel.Query("CIPPORT 49483", token);
                    Check(await Route(true) == "empty-49483");
                }
                if (link!.StartsWith("empty-", StringComparison.Ordinal))
                    await panel.Query("ADDMASTER " + ipId + " " + host, token);
                Check(await Route(true) == "assigned-49483");
                phase = "blank";
                await Display(true);
                if (link == "empty-41794")
                {
                    phase = "restart";
                    await panel.Dispatch("REBOOT", token);
                    return Result("restarting");
                }
            }
            else
            {
                phase = "route";
                await Route(false);
                phase = "changed";
                Check(await Display(false) == stamp);
            }

            phase = "transfer";
            var archive = incoming!.Project + ".vtz";
            await panel.Stage(archive, file, token);
            phase = "readback";
            Check(await panel.Digest(archive, token) == incoming.Hash);
            var pending = await panel.Display(token);
            var staged = pending.Single(x => x.Name.EndsWith(".vtz", StringComparison.OrdinalIgnoreCase));
            Check(staged.File && staged.Name.Equals(archive, StringComparison.OrdinalIgnoreCase) && staged.Length == file.Length);
            if (expected != null)
                Check(pending.Single(x => x.Name.Equals("~.Manifest.dat", StringComparison.OrdinalIgnoreCase)).Stamp.ToString() == stamp);
            else
                Check(pending.All(x => x == staged || x is { File: true, Length: 0 } && x.Name.Equals("user.hash", StringComparison.OrdinalIgnoreCase)));
            Check(await Route(expected == null) == "assigned-49483");
            phase = "activation";
            await panel.Dispatch("PROJECTLOAD", token);
            return Result("requested");
        }
        catch (ReviewException) { throw; }
        catch (Exception) { return Result("failed"); }
    }
}