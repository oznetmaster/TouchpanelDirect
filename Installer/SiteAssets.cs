// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using CrestronHomeDevTools;
using Renci.SshNet;

namespace TouchpanelDirect.Setup;

// Immutable, site-supplied assets. Publish the Go manifest last. Never replace a live project.
internal static class SiteAssets
{
    internal const string ROOT = Runtime.ProjectHost.DirectoryPath;
    internal sealed record Asset(string Name, byte[] Data)
    {
        public string Digest => Convert.ToHexString(SHA256.HashData(Data));
    }

    internal static Asset[] Inspect(string folder)
    {
        return Validate(Directory.EnumerateFiles(folder).Select(path =>
        {
            var file = new FileInfo(path);
            if (file.LinkTarget != null || file.Length > 67108864)
                throw new ReviewException("Choose ordinary files of at most 64 MiB.");
            return new Asset(file.Name, File.ReadAllBytes(path));
        }));
    }

    internal static Asset[] Validate(IEnumerable<Asset> selected)
    {
        var files = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var asset in selected)
        {
            string name = asset.Name;
            bool icon = Regex.IsMatch(name, @"\A[0-9a-f]{12}\.png\z");
            bool project = Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,62}(_Manifest\.xml|\.zip)\z");
            var limit = icon ? 131072 : name.EndsWith(".zip", StringComparison.Ordinal) ? 67108864 : 1048576;
            total += asset.Data.Length;
            if ((!icon && !project) || asset.Data.Length < 1 || asset.Data.Length > limit ||
                total > 100663296 || files.Count >= 1024)
                throw new ReviewException("Select a dedicated folder with Go projects and app PNG files only.");
            if (!files.TryAdd(name, asset))
                throw new ReviewException("Duplicate asset name.");
            if (icon)
            {
                if (!asset.Data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new ReviewException("Invalid PNG signature.");
            }
            else if (name.EndsWith(".zip", StringComparison.Ordinal))
            {
                using var zip = new ZipArchive(new MemoryStream(asset.Data), ZipArchiveMode.Read);
                if (zip.Entries.Count == 0 || zip.Entries.Any(e =>
                    e.FullName.StartsWith('/') || e.FullName.Contains(':') || e.FullName.Contains('\\') ||
                    e.FullName.Split('/').Contains("..")))
                    throw new ReviewException("Review Go project archive entries.");
            }
            else
            {
                using var reader = XmlReader.Create(new MemoryStream(asset.Data),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (reader.Read()) { }
            }
        }

        if (files.Count == 0)
            throw new ReviewException("No site files selected.");
        foreach (string name in files.Keys)
        {
            string? pair = name.EndsWith(".xml", StringComparison.Ordinal) ? name[..^13] + ".zip" :
                name.EndsWith(".zip", StringComparison.Ordinal) ? name[..^4] + "_Manifest.xml" : null;
            if (pair != null && (!files.TryGetValue(pair, out var other) || other.Name != pair))
                throw new ReviewException("Include both files for each Go project, using matching names.");
        }
        return files.Values.OrderBy(a => a.Name.EndsWith(".xml", StringComparison.Ordinal))
            .ThenBy(a => a.Name, StringComparer.Ordinal).ToArray();
    }

    internal static bool Same(SftpClient sftp, string path, Asset asset)
    {
        var attrs = sftp.GetAttributes(path);
        if (!attrs.IsRegularFile || attrs.Size != asset.Data.Length)
            return false;
        using var stream = sftp.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)) == asset.Digest;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static async Task<int> Stage(Site site, Asset[] files, CancellationToken token)
    {
        if (!site.EnableCommissioning)
            throw new ReviewException("Commissioning is disabled for this site.");
        var auth = ProcessorList.Resolve(DevToolsCredentialBindings.Read(site.Bindings), DevToolsCredentialPurpose.Processor, site.Host);
        if (string.IsNullOrWhiteSpace(auth.SshFingerprint) || string.IsNullOrWhiteSpace(auth.CertificateSha256))
            throw new ReviewException("Verify processor identities first.");
        var cred = new NetworkCredential(auth.UserName, auth.Password);
        await using var home = await ConfigurationClient.ConnectAsync(new ProcessorConnectionOptions
            { Host = site.Host, CertificateSha256 = auth.CertificateSha256 }, cred, token);
        var inventory = await home.GetDevicesAsync(token);
        if (inventory.Count(d => d.Model == RoomCommissioning.ParentModel &&
            d.PropertyValues.TryGetValue("cp.driverInformation:version", out var version) &&
            PlatformInstall.Build(version.ToString())) != 1)
            throw new ReviewException("Install the matching platform first.");
        using var lease = await ProcessorOperationLease.AcquireAsync(site.Host, cred, auth.SshFingerprint,
            Guid.NewGuid().ToString("N"), token);
        try
        {
            using var sftp = new SftpClient(site.Host, cred.UserName, cred.Password);
            sftp.HostKeyReceived += (_, e) => e.CanTrust = e.FingerPrintSHA256 == auth.SshFingerprint;
            sftp.OperationTimeout = TimeSpan.FromSeconds(30);
            await sftp.ConnectAsync(token);
            if (!sftp.Exists(ROOT))
                sftp.CreateDirectory(ROOT);
            foreach (var file in files)
            {
                var path = ROOT + "/" + file.Name;
                if (sftp.Exists(path) && !Same(sftp, path, file))
                    throw new ReviewException("A different asset already uses that name. Choose a new project or icon name.");
            }

            int added = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var path = ROOT + "/" + file.Name;
                if (sftp.Exists(path))
                {
                    if (!Same(sftp, path, file))
                        throw new IOException("An asset changed during staging.");
                    continue;
                }
                var temporary = ROOT + "/" + Guid.NewGuid().ToString("N") + ".part";
                using var input = new MemoryStream(file.Data);
                sftp.UploadFile(input, temporary, false);
                if (!Same(sftp, temporary, file))
                    throw new IOException("Asset failed readback.");
                sftp.RenameFile(temporary, path);
                if (!Same(sftp, path, file))
                    throw new IOException("Final asset failed readback.");
                added++;
            }
            return added;
        }
        finally
        {
            await lease.ReleaseAsync(CancellationToken.None);
        }
    }
}
