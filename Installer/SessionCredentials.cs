// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using System.Security.Cryptography;
using System.Text.Json;

namespace TouchpanelDirect.Setup;

// One instance per installer process. Never put login data in the browser or a project ticket.
internal sealed class SessionCredentials : IDisposable
{
    internal readonly record struct Scope(DevToolsCredentialBindings Bindings,
        DevToolsCredentialPurpose Purpose, string Host);

    internal readonly record struct Version(Guid Store, string Keychain, double Modified);

    private sealed record Entry(Version Version, byte[] Data, DateTimeOffset Used);

    private static readonly TimeSpan IDLE = TimeSpan.FromMinutes(10);
    private readonly TimeProvider clock;
    private readonly ITimer timer;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<Scope, Entry> entries = new();
    private bool stopped;

    internal int Count => entries.Count;
    internal int ProcessorReads { get; private set; }
    internal int PanelReads { get; private set; }
    internal int Hits { get; private set; }

    internal SessionCredentials(TimeProvider clock)
    {
        this.clock = clock;
        timer = clock.CreateTimer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // DevTools exposes a synchronous Keychain call. Serialize misses so concurrent
    // requests for the same login cannot open overlapping permission dialogs.
    internal DevToolsStoredCredential Resolve(Scope scope, Func<Version?> inspect,
        Func<DevToolsStoredCredential> read)
    {
        gate.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(stopped, this);
            if (scope.Purpose is not (DevToolsCredentialPurpose.Processor or DevToolsCredentialPurpose.CrestronDevice))
                throw new ArgumentOutOfRangeException(nameof(scope));

            Version? version = inspect();
            DateTimeOffset now = clock.GetUtcNow();
            Prune(now);
            if (entries.TryGetValue(scope, out var entry))
            {
                if (version == entry.Version)
                {
                    var login = JsonSerializer.Deserialize<DevToolsStoredCredential>(entry.Data)
                        ?? throw new InvalidDataException();
                    Validate(scope, login);
                    entries[scope] = entry with { Used = now };
                    Hits++;
                    return login;
                }
                Remove(scope);
            }

            if (scope.Purpose == DevToolsCredentialPurpose.Processor)
                ProcessorReads++;
            else
                PanelReads++;
            var value = read();
            Validate(scope, value);
            if (version.HasValue && version == inspect())
            {
                entries.Add(scope, new Entry(version.Value,
                    JsonSerializer.SerializeToUtf8Bytes(value), clock.GetUtcNow()));
            }
            return value;
        }
        catch
        {
            Remove(scope);
            throw;
        }
        finally
        {
            try { Schedule(); }
            finally { gate.Release(); }
        }
    }

    private static void Validate(Scope scope, DevToolsStoredCredential login)
    {
        if (login.Purpose != scope.Purpose ||
            !string.Equals(login.Host, scope.Host, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The login does not match the requested endpoint.");
    }

    private void Remove(Scope scope)
    {
        if (entries.Remove(scope, out var entry))
            CryptographicOperations.ZeroMemory(entry.Data);
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var pair in entries)
        {
            if (now < pair.Value.Used || now - pair.Value.Used >= IDLE)
                Remove(pair.Key);
        }
    }

    private void Schedule()
    {
        if (stopped)
            return;
        var delay = Timeout.InfiniteTimeSpan;
        if (entries.Count > 0)
        {
            delay = entries.Values.Min(x => x.Used) + IDLE - clock.GetUtcNow();
            if (delay < TimeSpan.Zero || delay > IDLE)
                delay = TimeSpan.Zero;
        }
        timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void Expire()
    {
        gate.Wait();
        try
        {
            if (stopped)
                return;
            Prune(clock.GetUtcNow());
            Schedule();
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        gate.Wait();
        try
        {
            if (stopped)
                return;
            stopped = true;
            timer.Dispose();
            foreach (var key in entries.Keys)
                Remove(key);
        }
        finally { gate.Release(); }
    }
}
