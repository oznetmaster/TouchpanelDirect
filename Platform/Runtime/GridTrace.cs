// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace TouchpanelDirect.Runtime
{
    // One bounded timeline per configured panel and grid. No URLs or titles.
    // Page is the driver's selected page, not a claim about pixels on the glass.
    internal sealed class GridTrace
    {
        private readonly Queue<string> recent = new Queue<string>();
        private readonly Action changed;
        private readonly string name;
        private readonly int capacity;
        private int page, sequence;
        internal GridTrace(string panel, int slot, int capacity, Action changed)
        {
            name = panel + " grid " + slot;
            this.capacity = capacity;
            this.changed = changed;
        }
        private void Add(string text)
        {
            if (recent.Count == 64) recent.Dequeue();
            recent.Enqueue(DateTime.UtcNow.ToString("HHmmss.fff", CultureInfo.InvariantCulture) + " p" + page + " " + text);
            changed();
        }
        internal void Page(int number)
        {
            lock (recent)
            {
                if (page == number) return;
                page = number;
                Add(number == 0 ? "exit" : "enter");
            }
        }
        internal void Send(string kind, int join)
        {
            lock (recent) Add(kind + join);
        }
        // Match requests to serial sends without recording the host, app or URL.
        private static string Token(string value)
        {
            int start = value.LastIndexOf("/roku-", StringComparison.Ordinal);
            if (start < 0) start = value.LastIndexOf("/appl-", StringComparison.Ordinal);
            if (start < 0 || value.Length != start + 34) return "";
            string key = value.Substring(start + 6, 8);
            return Array.TrueForAll(key.ToCharArray(), Uri.IsHexDigit) ? " @" + key : "";
        }
        internal void Address(int join, string value)
        {
            lock (recent) Add("url" + join + Token(value));
        }
        internal int Begin(int index, string path)
        {
            lock (recent)
            {
                int request = ++sequence;
                Add("req#" + request + " tile=" + (1 + index / capacity) + "." + (1 + index % capacity) + Token(path));
                return request;
            }
        }
        internal void End(int request, string result)
        {
            lock (recent) Add(result + "#" + request);
        }
        internal string Snapshot()
        {
            lock (recent) return recent.Count == 0 ? "" : " | " + name + " " + string.Join("; ", recent);
        }
    }
}
