// Copyright (c) 2026 Neil Colvin. See LICENSE.
#if NET10_0_OR_GREATER
#nullable disable
#endif
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TouchpanelDirect.Runtime
{
    // Different driver instances can be hosted in separate application domains.
    // Share one local subscription per player, independent of panel count.
    internal sealed class AppGridSubscription : IDisposable
    {
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly string player;
        private readonly int source;
        private Tuple<string[], string[], Func<string, bool>> current;
        internal Tuple<string[], string[], Func<string, bool>> Current => Volatile.Read(ref current);

        internal AppGridSubscription(string player, int source)
        {
            this.player = player;
            this.source = source;
        }

        internal volatile Action Changed;
        // Only one outstanding request per player. Legacy TDG1 publishers
        // close on an invalid index. Don't probe them on subsequent opens.
        private int awaitingReceipt;
        internal void Open()
        {
            if (!player.StartsWith("roku:", StringComparison.Ordinal)) return;
            var live = Current;
            if (live != null && Interlocked.CompareExchange(ref awaitingReceipt, 1, 0) == 0 &&
                !live.Item3(null))
                Volatile.Write(ref awaitingReceipt, 0);
        }

        private void Publish(Tuple<string[], string[], Func<string, bool>> value)
        {
            if (Interlocked.Exchange(ref current, value) != value) Changed?.Invoke();
        }

        internal void Start() => _ = Task.Run(RunAsync);

        private static async Task ReadAsync(Stream stream, byte[] data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                int count = await stream.ReadAsync(data, offset, data.Length - offset).ConfigureAwait(false);
                if (count == 0)
                    throw new EndOfStreamException();
                offset += count;
            }
        }

        private async Task RunAsync()
        {
            int delay = 500;
            var token = stop.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using (var client = new TcpClient(AddressFamily.InterNetwork))
                    using (token.Register(client.Dispose))
                    {
                        await client.ConnectAsync(IPAddress.Loopback, 20000 + source % 10000).ConfigureAwait(false);
                        var stream = client.GetStream();
                        var size = new byte[4];
                        using (var timeout = new Timer(_ => client.Dispose(), null, 5000, Timeout.Infinite))
                        {
                            await ReadAsync(stream, size).ConfigureAwait(false);
                            int length = BitConverter.ToInt32(size, 0);
                            if (length < 5 || length > 262144)
                                throw new InvalidDataException();
                            var data = new byte[length];
                            await ReadAsync(stream, data).ConfigureAwait(false);
                            Bind(client, stream, data);
                        }
                        delay = 500;
                        // No polling. The publisher retires this connection on any
                        // change in inventory, readiness or driver ownership.
                        while (await stream.ReadAsync(size, 0, 1).ConfigureAwait(false) != 0)
                        {
                            if (size[0] != 255 || Interlocked.Exchange(ref awaitingReceipt, 0) != 1)
                                throw new InvalidDataException();
                        }
                    }
                }
                catch (Exception)
                {
                    // A missing driver or incompatible endpoint leaves all tiles disabled.
                }
                finally
                {
                    Publish(null);
                }

                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    delay = Math.Min(30000, 2 * delay);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private void Bind(TcpClient client, NetworkStream stream, byte[] data)
        {
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                if (reader.ReadString() != "TDG1/" + player)
                    throw new InvalidDataException();
                int count = reader.ReadInt32();
                if (count < 0 || count > 1024)
                    throw new InvalidDataException();

                var ids = new string[count];
                var names = new string[count];
                for (int i = 0; i < count; i++)
                {
                    ids[i] = reader.ReadString();
                    names[i] = reader.ReadString();
                    if (string.IsNullOrWhiteSpace(ids[i]) || ids[i].Length > 512 || names[i].Length > 1024)
                        throw new InvalidDataException();
                }
                if (reader.BaseStream.Position != data.Length)
                    throw new InvalidDataException();

                int writing = 0;
                Tuple<string[], string[], Func<string, bool>> snapshot = null;
                bool Send(string id)
                {
                    int index = Array.IndexOf(ids, id);
                    if ((id != null && index < 0) || !ReferenceEquals(Current, snapshot) || stop.IsCancellationRequested ||
                        Interlocked.CompareExchange(ref writing, 1, 0) != 0)
                        return false;
                    _ = SubmitAsync(index);
                    return true;
                }
                async Task SubmitAsync(int index)
                {
                    try
                    {
                        await stream.WriteAsync(BitConverter.GetBytes(index), 0, 4).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        client.Dispose();
                    }
                    finally
                    {
                        Volatile.Write(ref writing, 0);
                    }
                }
                snapshot = Tuple.Create(ids, names, (Func<string, bool>)Send);
                Publish(snapshot);
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            Publish(null);
        }
    }
}
