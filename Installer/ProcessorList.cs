// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;

namespace TouchpanelDirect.Setup;

internal static class ProcessorList
{
#if DEVTOOLS_KEYCHAIN
    internal static SessionCredentials? Session { get; } =
        OperatingSystem.IsMacOS() ? new SessionCredentials(TimeProvider.System) : null;
#endif

    // A 1.36 Windows build can still run the offline designer on macOS.
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    [System.Runtime.Versioning.SupportedOSPlatformGuard("macos")]
    internal static bool Available => OperatingSystem.IsWindows()
#if DEVTOOLS_KEYCHAIN
        || OperatingSystem.IsMacOS()
#endif
        ;

    internal static DevToolsStoredCredential Resolve(DevToolsCredentialBindings bindings,
        DevToolsCredentialPurpose purpose, string host)
    {
        if (OperatingSystem.IsWindows())
            return bindings.Resolve(purpose, host);
#if DEVTOOLS_KEYCHAIN
        if (OperatingSystem.IsMacOS())
        {
            var scope = new SessionCredentials.Scope(bindings, purpose, host);
            return Session!.Resolve(scope, () => OperatingSystem.IsMacOS() ? MacCredentialVersion.Inspect(scope) : null,
                () => bindings.Resolve(purpose, host));
        }
#endif
        throw new PlatformNotSupportedException("Install a build with Keychain support for live Mac access.");
    }

    internal static string DefaultFile(bool test)
    {
        string home = test ? Environment.CurrentDirectory :
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(home))
            throw new DirectoryNotFoundException("Local application data is unavailable.");
        return Path.Combine(home, "TouchpanelDirect", "Processors.json");
    }

    static string Canonical(string address)
    {
        string host = address.Trim().TrimEnd('.');
        return IPAddress.TryParse(host, out var ip) ? ip.ToString() : host.ToLowerInvariant();
    }

    static string LocalFile(string input, params string[] extensions)
    {
        string path = input.Trim().Trim('"');
        if (path.StartsWith("~/", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        if (OperatingSystem.IsWindows())
            path = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            !extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) ||
            !File.Exists(path))
            throw new ReviewException("Enter an existing local file path with a supported extension.");
        return Path.GetFullPath(path);
    }

    internal static Site[] Add(string file, Site[] current, Site input)
    {
        if (!Available)
            throw new ReviewException("Live connections require a supported DevTools credential store. You can still work offline.");
        string name = input.Name?.Trim() ?? "";
        string host = input.Host?.Trim() ?? "";
        if (name.Length is 0 or > 100 || name.Any(char.IsControl) || host.Length is 0 or > 253 ||
            Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains('%'))
            throw new ReviewException("Enter a label and the processor IP address or DNS name saved in DevTools.");
        string folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        using var lease = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var rows = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file))!.AsArray() : new JsonArray();
        var saved = rows.Deserialize<Site[]>()!;
        if (saved.Any(s => Canonical(s.Host) == Canonical(host)))
            throw new ReviewException("That address is already saved. Choose the existing processor or correct the address.");
        if (!current.SequenceEqual(saved))
            throw new ReviewException("Another window changed the processor list. Restart before adding a processor.");
        string bindings = LocalFile(input.Bindings ?? "", OperatingSystem.IsWindows() ? [".json", ".setup"] : [".json"]);
        try
        {
            var login = Resolve(DevToolsCredentialBindings.Read(bindings), DevToolsCredentialPurpose.Processor, host);
            if (string.IsNullOrWhiteSpace(login.CertificateSha256) ||
                input.EnableCommissioning && string.IsNullOrWhiteSpace(login.SshFingerprint))
                throw new ReviewException("Verify the saved HTTPS certificate and the commissioning SSH fingerprint in DevTools.");
        }
        catch (ReviewException) { throw; }
        catch (Exception)
        {
            throw new ReviewException("Check the processor name or address, bindings file and saved DevTools Processor entry for this account.");
        }
        string? weather = null;
        if (input.EnableCommissioning)
        {
            if (input.NoWeather == !string.IsNullOrWhiteSpace(input.WeatherKeyFile))
                throw new ReviewException("Choose no weather or supply the existing weather key file.");
            if (!input.NoWeather)
                weather = LocalFile(input.WeatherKeyFile!, ".txt", ".key");
        }
        var entry = new Site(name, host, bindings, input.EnableCommissioning, weather,
            input.EnableCommissioning && input.NoWeather);
        rows.Add(JsonSerializer.SerializeToNode(entry));
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, rows);
                stream.Flush(true);
            }
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
        return [.. saved, entry];
    }
}
