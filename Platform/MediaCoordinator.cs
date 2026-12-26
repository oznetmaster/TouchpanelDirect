// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using TouchpanelDirect.Runtime;

namespace TouchpanelDirect
{
    // One authenticated reader per platform. Each room still owns its own command queue.
    internal sealed class MediaCoordinator : IDisposable
    {
        private readonly RoomMedia[] rooms;
        private readonly SemaphoreSlim wake = new SemaphoreSlim(0, 1);
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly Func<string, bool, string, Type, CancellationToken, Task<object>> send;
        private readonly Dictionary<int, RoomMedia.Source[]> sources = new Dictionary<int, RoomMedia.Source[]>();
        private string session;
        private int pending;
        private int stopped;

        internal MediaCoordinator(IEnumerable<RoomMedia> all,
            Func<string, bool, string, Type, CancellationToken, Task<object>> transport = null)
        {
            rooms = all.ToArray();
            send = transport ?? SendAsync;
            foreach (var room in rooms)
                room.SharedWake = Signal;
        }

        private void Signal()
        {
            if (Volatile.Read(ref stopped) == 0 && Interlocked.Exchange(ref pending, 1) == 0)
            {
                try { wake.Release(); }
                catch (ObjectDisposedException) { }
            }
        }

        private async Task<object> SendAsync(string route, bool post, string key, Type type, CancellationToken ct)
        {
            var request = rooms[0].CreateRequest(route, post, key);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(4000);
                using (var response = await request.GetResponseAsync().ConfigureAwait(false))
                using (var body = response.GetResponseStream())
                using (var buffer = new MemoryStream())
                {
                    await body.CopyToAsync(buffer, 81920, deadline.Token).ConfigureAwait(false);
                    buffer.Position = 0;
                    return new DataContractJsonSerializer(type).ReadObject(buffer);
                }
            }
        }

        private async Task<T> Request<T>(string route, CancellationToken token, bool post = false)
        {
            token.ThrowIfCancellationRequested();
            return (T)await send(route, post, session, typeof(T), token).ConfigureAwait(false);
        }

        private async Task Post(RoomMedia room, string command, CancellationToken token)
        {
            try
            {
                var result = await Request<RoomMedia.Result>("mediarooms/" + room.Site.RoomId + "/" + command,
                    token, true).ConfigureAwait(false);
                if (!string.Equals(result.status, "success", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Home declined media command");
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                // A timed-out command may already have taken effect. Read back, never replay.
                room.CommandError(error);
            }
        }

        private async Task Apply(RoomMedia target, RoomMedia.Room item, CancellationToken token)
        {
            int id = target.Site.RoomId;
            try
            {
                if (item == null || string.IsNullOrEmpty(item.currentPowerState))
                    throw new InvalidDataException("Room missing or duplicated");
                bool off = string.Equals(item.currentPowerState, "off", StringComparison.OrdinalIgnoreCase);
                if (item.availableSources == null && sources.TryGetValue(id, out var known))
                    item.availableSources = known;
                if (item.availableSources == null || (!off && !item.currentSourceId.HasValue))
                {
                    var detail = await Request<RoomMedia.Rooms>("mediarooms/" + id, token).ConfigureAwait(false);
                    item = detail.mediaRooms.Single();
                    if (item.id != id || item.availableSources == null)
                        throw new InvalidDataException("Incomplete room detail");
                }
                token.ThrowIfCancellationRequested();
                var mute = target.ObserveRoom(item);
                if (mute == null)
                    return;

                int attempt = target.ClaimMute(mute);
                if (attempt == 0)
                    return;

                if (attempt == 1)
                {
                    // Preserve the installer sequence, including supplementary actions.
                    string outcome = mute.RaiseEvent();
                    if (outcome == "unmapped")
                        target.CancelMute();
                    mute.Trace(outcome);
                    return;
                }

                // Recovery must never replay the toggle or a dealer sequence.
                await Post(target, "mute", token).ConfigureAwait(false);
                mute.Trace("room mute request " + attempt);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                target.Unavailable(error);
            }
        }

        internal async Task RefreshAsync(CancellationToken token)
        {
            if (session == null)
            {
                var login = await Request<RoomMedia.LoginResult>("login", token).ConfigureAwait(false);
                session = login.authKey ?? login.AuthKey ?? login.authkey;
                if (string.IsNullOrEmpty(session))
                    throw new InvalidDataException("Missing Home session");
            }
            var commands = new List<Task>();
            foreach (var room in rooms)
            {
                var command = room.TakeCommand();
                if (command != null)
                    commands.Add(Post(room, command, token));
            }
            if (commands.Count > 0)
                await Task.WhenAll(commands).ConfigureAwait(false);

            var data = await Request<RoomMedia.Rooms>("mediarooms", token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var byId = data.mediaRooms.ToLookup(r => r.id);
            var reads = new List<Task>();
            foreach (var room in rooms)
            {
                var matches = byId[room.Site.RoomId];
                reads.Add(Apply(room, matches.Count() == 1 ? matches.First() : null, token));
            }
            await Task.WhenAll(reads).ConfigureAwait(false);
            // Cache only validated route lists. Reset on invalid source or login failure.
            foreach (var room in rooms)
            {
                int id = room.Site.RoomId;
                if (room.SourceFor(1) == 0)
                    sources.Remove(id);
                else if (room.LastSources != null)
                    sources[id] = room.LastSources;
            }
        }

        internal Task Start() => Task.Run(RunAsync);

        private async Task RunAsync()
        {
            var token = cancel.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int delay = 2000;
                    try
                    {
                        await RefreshAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (!token.IsCancellationRequested)
                    {
                        session = null;
                        sources.Clear();
                        foreach (var room in rooms)
                            room.Unavailable(error);
                        delay = 5000;
                    }
                    await wake.WaitAsync(delay, token).ConfigureAwait(false);
                    Interlocked.Exchange(ref pending, 0);
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally
            {
                wake.Dispose();
                cancel.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopped, 1) == 0)
                cancel.Cancel();
        }
    }
}
