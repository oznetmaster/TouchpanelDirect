// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;

namespace TouchpanelDirect.Runtime
{
    // RoomMedia owns this state. Only the coordinator performs network I/O.
    internal sealed class StartupMute
    {
        private const int ARM_MS = 16000;
        internal const int EXPIRE_MS = 30000;
        private const int MAX_REQUESTS = 9; // One programmed event, then at most eight discrete commands.
        private const int FAST_RETRY_MS = 1500;
        private const int SLOW_RETRY_MS = 3500;

        private enum Phase
        {
            Idle,
            Armed,
            Pending,
            Confirming
        }

        internal sealed class Intent
        {
            internal readonly Func<bool> Connected;
            internal readonly Func<string> RaiseEvent;
            internal readonly Action<string> Trace;

            internal Intent(Func<bool> connected, Func<string> raiseEvent, Action<string> trace)
            {
                Connected = connected;
                RaiseEvent = raiseEvent;
                Trace = trace;
            }
        }

        private Phase phase;
        private Intent intent;
        private bool selected;
        private int? firstMuted;
        private int started;
        private int lastRequest;
        private int attempts;

        internal int Target { get; private set; }

        private static uint Elapsed(int now, int since) => unchecked((uint)(now - since));

        private bool Expired(int now) =>
            Elapsed(now, started) >= (phase == Phase.Armed ? ARM_MS : EXPIRE_MS);

        // Normally 2, 4, 8, 12, 16, 20, 24 and 28 seconds on the shared refresh.
        // Measure from the last actual request so unrelated refreshes cannot
        // exhaust the budget early or cause a burst after a delayed response.
        private bool RequestDue(int now) =>
            attempts == 0 || Elapsed(now, lastRequest) >= (attempts <= 2 ? FAST_RETRY_MS : SLOW_RETRY_MS);

        internal void Reset()
        {
            Target = 0;
            selected = false;
            firstMuted = null;
            attempts = 0;
            intent = null;
            phase = Phase.Idle;
        }

        internal void Select(int id, bool starting, int now)
        {
            if (id > 0 && id == Target && !Expired(now))
                return;

            Reset();
            if (!starting || id <= 0)
                return;

            Target = id;
            started = now;
            phase = Phase.Armed;
        }

        internal string Hold(Func<bool> connected, Func<string> raiseEvent, Action<string> trace, int now)
        {
            if (Expired(now))
                Reset();

            // A distinct later tap while the room still reports muted is
            // ordinary user control. Retire the unsent intent before toggling.
            if (phase == Phase.Pending && firstMuted.HasValue &&
                Elapsed(now, firstMuted.Value) >= FAST_RETRY_MS)
                Reset();

            switch (phase)
            {
                case Phase.Armed:
                    intent = new Intent(connected, raiseEvent, trace);
                    phase = Phase.Pending;
                    return "startup Mute pending";
                case Phase.Pending:
                case Phase.Confirming:
                    return "startup Mute already pending";
                default:
                    return null;
            }
        }

        // Called once per existing shared refresh. No timer and no retry on
        // transport failure. Only the first attempt can raise the programmed event.
        internal Intent Observe(bool on, bool off, int id, string mute, int now, out string outcome)
        {
            outcome = null;
            if (phase == Phase.Idle)
                return null;

            if ((id > 0 && id != Target) || (selected && (off || !on || id != Target)))
                return Finish("cancelled", out outcome);

            // The last command may succeed just before the deadline. Accept its
            // readback on this refresh, but never issue a command past expiry.
            bool muted = string.Equals(mute, "muted", StringComparison.OrdinalIgnoreCase);
            if (phase == Phase.Confirming && muted && on && id == Target)
                return Finish("mute confirmed", out outcome);

            if (Expired(now))
                return Finish(muted && firstMuted.HasValue ? "already muted" : "expired", out outcome);

            if (!on || id != Target)
                return null;

            selected = true;
            if (muted)
            {
                // Home can carry standby mute through several refreshes. Without
                // a dispatch this is not an acknowledgement. Never toggle against
                // muted feedback. An existing request stays bounded by EXPIRE_MS.
                if (!firstMuted.HasValue)
                    firstMuted = now;
                if (phase == Phase.Armed && Elapsed(now, firstMuted.Value) >= FAST_RETRY_MS)
                    Reset();

                return null;
            }

            firstMuted = null;
            if (!string.Equals(mute, "unmuted", StringComparison.OrdinalIgnoreCase))
                return null;

            switch (phase)
            {
                case Phase.Pending:
                    return intent;
                case Phase.Confirming:
                    if (attempts >= MAX_REQUESTS)
                        return Finish("mute unconfirmed", out outcome);

                    return RequestDue(now) ? intent : null;
                default:
                    return null;
            }
        }

        private Intent Finish(string result, out string outcome)
        {
            var previous = intent;
            outcome = result;
            Reset();
            return previous;
        }

        // Recheck the exact intent after the connection check outside the room gate.
        internal int Claim(Intent candidate, bool connected, int now)
        {
            if (candidate == null || candidate != intent)
                return 0;

            if (!connected || Expired(now))
            {
                Reset();
                return 0;
            }

            if (!selected || attempts >= MAX_REQUESTS || !RequestDue(now))
                return 0;

            phase = Phase.Confirming;
            lastRequest = now;
            attempts++;
            return attempts;
        }
    }
}