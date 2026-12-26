// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime
{
    // One capture window per room. Only validated panel identities can create a buffer.
    internal sealed class InputHistory : IDisposable
    {
        internal const int CAPACITY = 24;
        private readonly ConcurrentDictionary<string, string[]> entries =
            new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);
        private readonly Action<InputHistory, string> publish;
        private volatile string latest = "Waiting for input";
        internal string Latest => stopped ? "" : latest;

        private int dirty;
        private int pending;
        private volatile bool stopped;

        internal InputHistory(Action<InputHistory, string> publish)
        {
            this.publish = publish;
        }

        internal void Record(string prefix, DateTime utc, string input, bool down, string decision, string outcome)
        {
            if (stopped)
                return;

            string line = prefix + " " + utc.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                + " " + input + (down ? "+ " : "- ") + decision + (outcome == null ? "" : " " + outcome);

            // Immutable snapshots keep concurrent readers safe during a gateway handover.
            entries.AddOrUpdate(prefix, _ => new[] { line }, (_, prior) =>
            {
                int count = Math.Min(prior.Length, CAPACITY - 1);
                var next = new string[count + 1];
                Array.Copy(prior, prior.Length - count, next, 0, count);
                next[count] = line;
                return next;
            });
            if (stopped)
            {
                entries.Clear();
                return;
            }
            Interlocked.Exchange(ref dirty, 1);
            Schedule();
        }

        internal string Snapshot() => stopped ? "" : string.Join("\n",
            entries.OrderBy(pair => pair.Key, StringComparer.Ordinal).SelectMany(pair => pair.Value));

        private void Schedule()
        {
            if (!stopped && Interlocked.CompareExchange(ref pending, 1, 0) == 0)
                _ = PublishAsync();
        }

        private async Task PublishAsync()
        {
            try
            {
                // Coalesce a burst without a periodic timer or a delay in the CIP reader.
                await Task.Delay(500).ConfigureAwait(false);
                Interlocked.Exchange(ref dirty, 0);
                if (!stopped)
                {
                    latest = Snapshot();
                    publish(this, latest);
                }
            }
            catch (Exception)
            {
                // A diagnostic subscriber must never interrupt control or trigger a retry loop.
            }
            finally
            {
                Interlocked.Exchange(ref pending, 0);
                if (Volatile.Read(ref dirty) != 0)
                    Schedule();
            }
        }

        public void Dispose()
        {
            stopped = true;
            latest = "";
            entries.Clear();
        }
    }
}
