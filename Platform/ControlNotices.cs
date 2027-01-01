// Copyright (c) 2026 Neil Colvin. MIT with Commons Clause. See LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TouchpanelDirect
{
    // Only the active source's label may be affected. There is no command path.
    internal sealed class ControlNotices : IDisposable
    {
        readonly Dictionary<int,DateTime> down = new Dictionary<int,DateTime>();
        UdpClient socket;
        volatile bool stopped;
        internal bool Start()
        {
            try
            {
                socket = new UdpClient(new IPEndPoint(IPAddress.Loopback,49490));
                socket.BeginReceive(Receive,null);
                return true;
            }
            catch (SocketException) { Dispose(); return false; }
        }
        void Receive(IAsyncResult result)
        {
            try
            {
                IPEndPoint peer = null;
                var bytes=socket.EndReceive(result,ref peer);
                if (peer.Address.Equals(IPAddress.Loopback) && bytes.Length<=17)
                    Apply(Encoding.ASCII.GetString(bytes),DateTime.UtcNow);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
            if (stopped) return;
            try { socket.BeginReceive(Receive,null); }
            catch (ObjectDisposedException) { }
            catch (SocketException) { Dispose(); }
        }
        internal Action Changed;
        internal DateTime NextExpiry(){
            var next=DateTime.MaxValue;
            lock(down){
                foreach(var d in down.Values)if(d<next)next=d;
                if(next<=DateTime.UtcNow){
                    var now=DateTime.UtcNow;
                    foreach(var id in new List<int>(down.Keys))if(down[id]<=now)down.Remove(id);
                    next=DateTime.MaxValue;
                    foreach(var d in down.Values)if(d<next)next=d;
                }
            }
            return next;
        }
        internal void Apply(string message,DateTime now)
        {
            var fields=message.Split(' ');
            int id;
            if (fields.Length!=3 || fields[0]!="TDC1" ||
                !int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out id) || id<=0) return;
            lock(down)
            {
                if (fields[2]=="1") down.Remove(id);
                if (fields[2]=="0")
                {
                    if (down.Count>=256)
                        foreach (var key in new List<int>(down.Keys)) if (down[key]<=now) down.Remove(key);
                    if (down.Count<256 || down.ContainsKey(id)) down[id]=now.AddSeconds(75);
                }
            }
            if(fields[2]=="0" || fields[2]=="1")Changed?.Invoke();
        }
        internal bool Offline(int id,DateTime now)
        {
            DateTime expires;
            if (id<=0 || stopped) return false;
            lock(down)
            {
                if (!down.TryGetValue(id,out expires)) return false;
                if (expires>now) return true;
                down.Remove(id);
                return false;
            }
        }
        public void Dispose()
        {
            stopped=true;
            socket?.Close();
        }
    }
}
