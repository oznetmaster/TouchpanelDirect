// Copyright (c) 2026 Neil Colvin. See LICENSE.
#if NET10_0_OR_GREATER
#nullable disable
#endif
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime
{
    // One resolver for the platform. RF panels fetch via the on-demand relay. Other panels download directly.
    internal sealed class AppleArtwork : IDisposable
    {
        [DataContract]
        private sealed class Reply
        {
            [DataMember(Name = "results")] public Listing[] Results { get; set; }
        }

        [DataContract]
        private sealed class Listing
        {
            [DataMember(Name = "bundleId")] public string Bundle { get; set; }
            [DataMember(Name = "artworkUrl100")] public string Icon { get; set; }
        }

        private sealed class Entry
        {
            internal string Url = "";
            internal long Due;
            internal int Busy;
            internal int Missing;
        }

        private const int MAX_ENTRIES = 1024;
        private readonly ConcurrentDictionary<string, Entry> entries = new ConcurrentDictionary<string, Entry>();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly object order = new object();
        private Task tail = Task.CompletedTask;
        private readonly HttpClient client;
        private readonly int spacing;
        private DateTime next;
        internal volatile Action Changed;
        private int version;
        private int hits;
        private int misses;
        private int errors;
        internal int Version => Volatile.Read(ref version);
        internal string Summary => "Apple icons " + hits + " matched " + misses + " missing " + errors + " errors";

        internal AppleArtwork(HttpMessageHandler handler = null, int spacing = 3200)
        {
            this.spacing = spacing;
            client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
                MaxResponseContentBufferSize = 512 * 1024
            };
        }

        // The retired tvOS listing no longer supplies art. Only translate
        // this publisher-verified image lookup, never the launch identity.
        internal static string ArtworkId(string id) =>
            id == "com.broadwayhd.appletv" ? "com.broadwayhd.ios" : id;

        internal bool Missing(string stores,string id)
        {
            if (id.StartsWith("com.apple.",StringComparison.OrdinalIgnoreCase)) return true;
            return entries.TryGetValue(stores+"/"+ArtworkId(id),out var item)
                && Volatile.Read(ref item.Missing)!=0;
        }

        // Only opt-in subpage grids. Use the normal lookup cache without
        // publishing joins or fetching any image bytes before source selection.
        internal void PrimeFirstPage(TileGrid grid)
        {
            if (grid.AppleStores == null || grid.SubpageCount <= 0 || stop.IsCancellationRequested) return;
            var ids = grid.Catalog()?.Item1;
            if (ids == null) return;
            int count = Math.Min(ids.Length, grid.Capacity);
            for (int i = 0; i < count; i++)
            {
                string id = ids[i];
                if (grid.Art != null && Array.Exists(grid.Art, a => a.Id == id)) continue;
                Get(grid.AppleStores, id);
            }
        }

        internal string Get(string stores, string id)
        {
            if (stop.IsCancellationRequested || string.IsNullOrEmpty(id) || id.Length > 200 ||
                id.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase))
                return "";
            foreach (char c in id)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '.'))
                    return "";

            id = ArtworkId(id);
            string key = stores + "/" + id;
            if (!entries.TryGetValue(key, out var item))
            {
                if (entries.Count >= MAX_ENTRIES)
                    return "";
                item = entries.GetOrAdd(key, _ => new Entry());
            }
            if (DateTime.UtcNow.Ticks >= Interlocked.Read(ref item.Due) &&
                Interlocked.CompareExchange(ref item.Busy, 1, 0) == 0)
                _ = ResolveAsync(item, stores, id, stop.Token);
            return Volatile.Read(ref item.Url);
        }

        internal static string Match(byte[] data, string id)
        {
            using (var stream = new MemoryStream(data))
            {
                var reply = (Reply)new DataContractJsonSerializer(typeof(Reply)).ReadObject(stream);
                if (reply?.Results == null)
                    throw new InvalidDataException();
                foreach (var row in reply.Results)
                {
                    if (row?.Bundle != id || string.IsNullOrEmpty(row.Icon) || row.Icon.Length > 230 ||
                        !Uri.TryCreate(row.Icon, UriKind.Absolute, out var link) ||
                        link.Scheme != "https" || !link.IsDefaultPort || link.UserInfo.Length != 0 ||
                        !link.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase) ||
                        link.Query.Length != 0 || link.Fragment.Length != 0 ||
                        !link.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal) ||
                        link.AbsoluteUri != row.Icon || !Array.TrueForAll(row.Icon.ToCharArray(), c => c >= 33 && c <= 126))
                        continue;
                    return row.Icon;
                }
            }
            return "";
        }

        // Admit each lookup in caller order before any work is dispatched. The
        // grid requests visible slots first. Fallback attempts rejoin at the tail.
        private Task<string> LookupAsync(string store, string id, bool tv, CancellationToken token)
        {
            lock (order)
            {
                // Continue on success, miss or failure. One bad listing must not
                // block later apps. Never execute HTTP work on the panel thread.
                var request = tail.ContinueWith(_ => FetchAsync(store, id, tv, token),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
                tail = request;
                return request;
            }
        }

        private async Task<string> FetchAsync(string store, string id, bool tv, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var delay = next - DateTime.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);
            next = DateTime.UtcNow.AddMilliseconds(spacing);
            string uri = "https://itunes.apple.com/lookup?bundleId=" + id + "&country=" + store +
                (tv ? "&entity=tvSoftware" : "");
            using (var response = await client.GetAsync(uri, token).ConfigureAwait(false))
            {
                if ((int)response.StatusCode == 429)
                    next = DateTime.UtcNow.AddMinutes(1);
                response.EnsureSuccessStatusCode();
                return Match(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false), id);
            }
        }

        private async Task ResolveAsync(Entry item, string stores, string id, CancellationToken token)
        {
            TimeSpan lifetime = TimeSpan.FromMinutes(5);
            try
            {
                foreach (var store in stores.Split(','))
                {
                    string url = await LookupAsync(store, id, false, token).ConfigureAwait(false);
                    if (url.Length == 0)
                        url = await LookupAsync(store, id, true, token).ConfigureAwait(false);
                    if (url.Length == 0)
                        continue;

                    lifetime = TimeSpan.FromDays(1);
                    Volatile.Write(ref item.Missing,0);
                    Interlocked.Increment(ref hits);
                    if (Interlocked.Exchange(ref item.Url, url) != url)
                    {
                        Interlocked.Increment(ref version);
                        Changed?.Invoke();
                    }
                    return;
                }
                Interlocked.Increment(ref misses);
                lifetime = TimeSpan.FromHours(6);
                if (Volatile.Read(ref item.Url).Length==0 && Interlocked.Exchange(ref item.Missing,1)==0)
                {
                    Interlocked.Increment(ref version);
                    Changed?.Invoke();
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                // Leave a previous successful link intact. Retry only on a later page view.
                Interlocked.Increment(ref errors);
            }
            finally
            {
                Interlocked.Exchange(ref item.Due, DateTime.UtcNow.Add(lifetime).Ticks);
                Volatile.Write(ref item.Busy, 0);
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            client.Dispose();
        }
    }
}
