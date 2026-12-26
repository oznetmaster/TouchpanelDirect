// Copyright (c) 2026 Neil Colvin. See LICENSE.
using Crestron.DeviceDrivers.EntityModel.Logging;
sealed class HostLog : DriverControllerLogger
{
    internal bool AllowDebug { get; set; } = true;
    internal readonly System.Collections.Concurrent.ConcurrentQueue<string> DebugMessages = new();
    public override bool IsEnabled(string id, LogEntryLevel level) => level != LogEntryLevel.Debug || AllowDebug;
    public override LogEntryLevel GetCurrentLevel(string id) => LogEntryLevel.Info;
    public override void Exception(string id, Exception ex, string message, params object[] values) =>
        throw new InvalidOperationException(message, ex);
    public override void Log(string id, LogEntryLevel l, string s)
    {
        if (l == LogEntryLevel.Error)
            throw new Exception(s);
        if (l == LogEntryLevel.Debug)
            DebugMessages.Enqueue(s);
    }
    public override void Log(string id, LogEntryLevel l, string s, params object[] v) => Log(id,l,s);
    public override void Log<T>(string id, LogEntryLevel l, string s, T a) => Log(id,l,s);
    public override void Log<T,U>(string id, LogEntryLevel l, string s, T a,U b) => Log(id,l,s);
    public override void Log<T,U,V>(string id, LogEntryLevel l, string s,T a,U b,V c) => Log(id,l,s);
}
