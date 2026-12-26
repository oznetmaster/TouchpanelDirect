// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using CrestronHomeDevTools;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace TouchpanelDirect.Setup;

// Only the reference and public identity are saved in a review. Recheck the binding and session on apply.
internal sealed record PanelAccess(string Entry, int Port, string Fingerprint)
{
    [SupportedOSPlatform("windows")]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static (PanelAccess Access, DevToolsStoredCredential Credential) Resolve(
        Site site, string? name, string address, PanelAccess? reviewed = null)
    {
        var bindings = DevToolsCredentialBindings.Read(site.Bindings);
        var entry = string.IsNullOrWhiteSpace(name) ? bindings.CrestronDevice : name.Trim();
        if (string.IsNullOrWhiteSpace(entry))
            throw new ReviewException("Enter the saved DevTools CrestronDevice entry name for this panel.");
        DevToolsStoredCredential credential;
        try
        {
            credential = ProcessorList.Resolve(bindings with { CrestronDevice = entry }, DevToolsCredentialPurpose.CrestronDevice, address);
        }
        catch (Exception)
        {
            throw new ReviewException("Check the panel entry name, device address and CrestronDevice purpose in the selected DevTools store.");
        }
        if (credential.Port is not (>= 1 and <= 65535) || string.IsNullOrWhiteSpace(credential.SshFingerprint))
            throw new ReviewException("Save a verified SSH fingerprint and port for this panel.");
        var access = new PanelAccess(entry, credential.Port.Value, credential.SshFingerprint);
        if (reviewed != null && access != reviewed)
            throw new ReviewException("The saved panel identity changed. Verify the SSH key and review again.");
        return (access, credential);
    }
}

internal sealed class PanelTransport : IPanelSession
{
    const string DISPLAY = "/display";
    readonly SshClient console;
    readonly SftpClient files;
    readonly string fingerprint;
    ShellStream? shell;
    long remaining = PanelArchive.MaxBytes * 5;

    internal PanelTransport(DevToolsStoredCredential device)
    {
        fingerprint = device.SshFingerprint!;
        console = new SshClient(device.Host, device.Port!.Value, device.UserName, device.Password);
        files = new SftpClient(device.Host, device.Port.Value, device.UserName, device.Password);
        files.OperationTimeout = TimeSpan.FromSeconds(30);
    }

    async Task Open(BaseClient client, CancellationToken token)
    {
        bool mismatch = false;
        client.HostKeyReceived += (_, key) =>
        {
            mismatch |= !string.Equals(key.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            key.CanTrust = !mismatch;
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(12);
        try
        {
            await client.ConnectAsync(timeout.Token);
        }
        catch (Exception) when (mismatch)
        {
            throw new ReviewException("The panel SSH key differs from the saved fingerprint. Verify the device before continuing.");
        }
        catch (SshAuthenticationException)
        {
            throw new ReviewException("Panel login rejected. Verify the panel’s own SSH and SFTP login in DevTools before retrying.");
        }
    }

    public async Task Connect(CancellationToken token)
    {
        await Open(console, token);
        shell = console.CreateShellStream("xterm", 120, 32, 800, 600, 65536);
        await Prompt(token);
        await Open(files, token);
    }

    async Task<string> Prompt(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var text = new StringBuilder();
        while (console.IsConnected && text.Length < 65536)
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (shell!.DataAvailable)
            {
                text.Append(shell.Read());
                var reply = text.ToString().Replace('\r', '\n').Trim();
                if (reply.EndsWith('>'))
                {
                    if (reply.Contains("ERROR:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    return reply;
                }
            }
            else await Task.Delay(40, timeout.Token);
        }
        throw new IOException();
    }

    public async Task<string> Query(string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        shell!.Write(command + "\r");
        return await Prompt(token);
    }

    public async Task Dispatch(string command, CancellationToken token)
    {
        if (command is not ("REBOOT" or "PROJECTLOAD")) throw new InvalidOperationException();
        token.ThrowIfCancellationRequested();
        shell!.Write(command + "\r");
        // Either command can close the console before it returns to the prompt.
        // The caller verifies the outcome independently and never repeats the command.
        try { await Prompt(token); }
        catch (Exception ex) when (ex is IOException or SshConnectionException or OperationCanceledException) { }
    }

    public async Task<DisplayItem[]> Display(CancellationToken token)
    {
        var entries = new List<DisplayItem>();
        await foreach (var item in files.ListDirectoryAsync(DISPLAY, token))
        {
            if (item.Name is "." or "..") continue;
            if (entries.Count >= 4096 || item.IsSymbolicLink) throw new InvalidDataException();
            entries.Add(new(item.Name, item.Length, item.IsRegularFile, item.LastWriteTimeUtc.Ticks));
        }
        return entries.ToArray();
    }

    public async Task<string> Digest(string path, CancellationToken token)
    {
        await using var stream = await files.OpenAsync(DISPLAY + "/" + path, FileMode.Open, FileAccess.Read, token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long length = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer, token)) > 0)
        {
            length += n;
            remaining -= n;
            if (length > PanelArchive.MaxBytes || remaining < 0) throw new InvalidDataException();
            hash.AppendData(buffer, 0, n);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public Task Stage(string path, Stream data, CancellationToken token) =>
        files.UploadFileAsync(data, DISPLAY + "/" + path, false, null, token);

    public void Dispose()
    {
        files.Dispose();
        shell?.Dispose();
        console.Dispose();
    }
}