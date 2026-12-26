// Copyright (c) 2026 Neil Colvin. See LICENSE.
using TouchpanelDirect.Setup;
using System.Security.Cryptography;

internal sealed class PanelTransferTests(PanelArchive project) : IPanelSession
{
    const string HOST = "192.0.2.8";
    const string ROW = "39 Gway ONLINE 49483 " + HOST;
    static readonly long Stamp = DateTime.UtcNow.Ticks;
    readonly List<string> writes = [];
    readonly List<DisplayItem> items = [];
    string row = ROW;
    int port = 49483;
    string serial = "AC5";
    string? staged;
    bool corrupt, mismatch, changed, disconnected;
    int reads;

    public Task Connect(CancellationToken token)
    {
        if (disconnected) throw new IOException();
        return Task.CompletedTask;
    }

    public Task<string> Query(string command, CancellationToken token)
    {
        if (command == "CIPPORT 49483")
        {
            writes.Add(command);
            port = 49483;
        }
        if (command == "ADDMASTER 39 " + HOST)
        {
            writes.Add(command);
            row = ROW;
        }
        string content = command switch
        {
            "ver" => project.Model + " [v3.002.1061 (Mar 2 2026), #" + serial + "]",
            "PROJECTINFO" => "VTZ=" + project.Project + ".vtz\nPanel=" + project.Model,
            "IPTABLE" => "IP Table:\nCIP_ID  Type    Status     DevID  Port   IP Address/SiteName      RoomId\n    " + row,
            "CIPPORT" => "Current CIP port = " + port,
            "CIPPORT 49483" or "ADDMASTER 39 " + HOST => "OK",
            _ => throw new InvalidOperationException()
        };
        return Task.FromResult(content + "\n" + project.Model + ">");
    }

    public Task Dispatch(string command, CancellationToken token)
    {
        writes.Add(command);
        return Task.CompletedTask;
    }

    public Task<DisplayItem[]> Display(CancellationToken token)
    {
        if (++reads == 2 && changed) items[0] = items[0] with { Stamp = Stamp + 1 };
        return Task.FromResult(items.ToArray());
    }

    public Task<string> Digest(string path, CancellationToken token)
    {
        if (path.EndsWith(".vtz")) return Task.FromResult(corrupt ? "bad" : staged!);
        return Task.FromResult(mismatch ? "bad" : project.Entries.Single(x => x.Path == path).Hash);
    }

    public async Task Stage(string path, Stream data, CancellationToken token)
    {
        writes.Add("stage");
        items.Add(new(path, data.Length, true, Stamp));
        staged = Convert.ToHexString(await SHA256.HashDataAsync(data, token));
    }

    public void Dispose() { }

    internal static async Task Test(byte[] bytes, PanelArchive project)
    {
        var folder = Directory.CreateTempSubdirectory("td-check-");
        var path = Path.Combine(folder.FullName, "incoming.vtz");
        await File.WriteAllBytesAsync(path, bytes);
        int count = 0;
        void Assert(bool ok, string name)
        {
            if (!ok) throw new Exception("Panel check failed " + name);
            count++;
        }

        PanelTransferTests Existing()
        {
            var p = new PanelTransferTests(project);
            p.items.Add(new("~.Manifest.dat", 64, true, Stamp));
            return p;
        }
        var review = await PanelTransfer.Run(Existing(), PanelOperation.Review, folder.FullName, HOST, "39", project);
        Assert(review.State == "ok", "review");
        async Task CheckLoad(PanelTransferTests panel, string phase, string writes = "", string? blank = null, string id = "39")
        {
            var result = await PanelTransfer.Run(panel, PanelOperation.Load, folder.FullName, HOST, id,
                blank == null ? project : null, review with { Link = blank }, project);
            string state = phase switch { "activation" => "requested", "restart" => "restarting", _ => "failed" };
            Assert(result.State == state && result.Phase == phase && string.Join(",",panel.writes) == writes,
                phase + " received " + result.Phase + " " + string.Join(",",panel.writes));
        }

        try
        {
            const string DEPLOY = "stage,PROJECTLOAD";
            await CheckLoad(Existing(), "activation", DEPLOY);
            await CheckLoad(Existing(), "identity", id: "39\rREBOOT");
            var panel = Existing();
            panel.disconnected = true;
            await CheckLoad(panel, "connection");
            panel = Existing();
            panel.serial = "BCD";
            await CheckLoad(panel, "identity");
            panel = Existing();
            panel.corrupt = true;
            await CheckLoad(panel, "readback", "stage");
            panel = Existing();
            panel.mismatch = true;
            await CheckLoad(panel, "content " + project.Entries[0].Path);
            panel = Existing();
            panel.changed = true;
            await CheckLoad(panel, "changed");
            panel = Existing();
            panel.items.Add(new("pending.VTZ", 100, true, Stamp));
            await CheckLoad(panel, "display");
            foreach (var row in new[] { "", "unknown", ROW + "\n" + ROW, ROW + "0", ROW.Replace("ONLINE","OFFLINE"), ROW.Replace("39","40") })
            {
                panel = Existing();
                panel.row = row;
                await CheckLoad(panel, "route");
            }
            var after = await PanelTransfer.Run(Existing(), PanelOperation.Verify, folder.FullName, HOST, "39", project, review);
            Assert(after.State == "failed" && after.Phase == "display", "unchanged project");
            after = await PanelTransfer.Run(Existing(), PanelOperation.Verify, folder.FullName, HOST, "39", project, review with { Stamp = "old" });
            Assert(after.State == "ok", "verified project");
            await CheckLoad(Existing(), "blank", blank: "assigned-49483");
            await CheckLoad(new(project) { row = "" }, "link", blank: "assigned-49483");
            await CheckLoad(new(project) { row = ROW + "\n" + ROW }, "link", blank: "assigned-49483");
            await CheckLoad(new(project) { row = "", port = 41794 }, "restart",
                "CIPPORT 49483,ADDMASTER 39 " + HOST + ",REBOOT", "empty-41794");
            await CheckLoad(new(project) { row = "" }, "activation", "ADDMASTER 39 " + HOST + "," + DEPLOY, "empty-49483");
            panel = new(project) { row = ROW.Replace("ONLINE","OFFLINE") };
            panel.items.Add(new("user.hash", 0, true, Stamp));
            await CheckLoad(panel, "activation", DEPLOY, "assigned-49483");
            panel.items.Clear();
            panel.items.Add(new("user.hash", 1, true, Stamp));
            panel.writes.Clear();
            await CheckLoad(panel, "blank", blank:"assigned-49483");
            await File.WriteAllTextAsync(path, "changed");
            await CheckLoad(Existing(), "archive");
            Console.WriteLine("PASS " + count + " panel deployment checks on " + project.Model);
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }
}