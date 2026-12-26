// Copyright (c) 2026 Neil Colvin. See LICENSE.
using CrestronHomeDevTools;
using TouchpanelDirect.Setup;

internal static class SessionCredentialTests
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static void Run()
    {
        const string HOST = "lab.invalid";
        var clock = new Clock();
        using var cache = new SessionCredentials(clock);
        var binding = new DevToolsCredentialBindings("store", Processor: "first") { CrestronDevice = "other" };
        var scope = new SessionCredentials.Scope(binding, DevToolsCredentialPurpose.Processor, HOST);
        var token = new SessionCredentials.Version(Guid.NewGuid(), "chain", 1);
        var saved = new DevToolsStoredCredential(scope.Purpose, HOST, "test", "synthetic", 22, SshFingerprint: "sample");
        static void Check(bool ok)
        {
            if (!ok)
                throw new Exception("Session credential regression.");
        }

        DevToolsStoredCredential Get() => cache.Resolve(scope, () => token, () => saved);
        Parallel.For(0, 12, _ => Check(Get() == saved));
        Check(cache.ProcessorReads == 1 && cache.Hits == 11);
        clock.Now = clock.Now.AddMinutes(9);
        Check(Get() == saved);
        clock.Now = clock.Now.AddMinutes(9);
        Check(Get() == saved && cache.ProcessorReads == 1);
        clock.Now = clock.Now.AddMinutes(10);
        Check(Get() == saved && cache.ProcessorReads == 2);
        token = token with { Modified = 2 };
        saved = saved with { Password = "rotated" };
        Check(Get() == saved && cache.ProcessorReads == 3);
        token = token with { Store = Guid.NewGuid() };
        Check(Get() == saved && cache.ProcessorReads == 4);
        token = token with { Keychain = "other" };
        Check(Get() == saved && cache.ProcessorReads == 5);

        cache.Resolve(scope, () => null, () => saved);
        Check(cache.Count == 0);
        try
        {
            cache.Resolve(scope, () => token, () => throw new UnauthorizedAccessException());
            throw new Exception("Expected a rejected login.");
        }
        catch (UnauthorizedAccessException) { }
        Check(cache.Count == 0);
        Check(Get() == saved);
        var other = scope with { Bindings = binding with { Processor = "second" } };
        var otherLogin = saved with { Password = "different" };
        Check(cache.Resolve(other, () => token, () => otherLogin) == otherLogin);
        var panel = scope with { Purpose = DevToolsCredentialPurpose.CrestronDevice };
        var device = saved with { Purpose = panel.Purpose };
        Check(cache.Resolve(panel, () => token, () => device) == device && cache.PanelReads == 1);
        try
        {
            cache.Resolve(scope with { Host = "other.invalid" }, () => token, () => saved);
            throw new Exception("Expected host mismatch.");
        }
        catch (InvalidDataException) { }
        Check(cache.Count == 3);
        cache.Dispose();
        Check(cache.Count == 0);
        try
        {
            Get();
            throw new Exception("Expected closed session.");
        }
        catch (ObjectDisposedException) { }
        Console.WriteLine("PASS session login reuse, expiry, isolation, rotation and shutdown");
    }
}
