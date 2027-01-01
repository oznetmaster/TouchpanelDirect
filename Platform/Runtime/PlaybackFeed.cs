#if NET10_0_OR_GREATER
#nullable disable
#pragma warning disable CS0649
#endif
// Copyright (c) 2026 Neil Colvin. MIT with Commons Clause. See LICENSE.
using System;
using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Runtime.Serialization;
using MediaFeedback;

namespace TouchpanelDirect.Runtime {
    [DataContract]
    internal sealed class PlaybackMap {
        [DataMember(IsRequired=true)] public int Slot;
        [DataMember(IsRequired=true)] public string Source;
        [DataMember(IsRequired=true)] public OutputMap[] Outputs;
        [DataMember] public string[] IconIds;
        internal TileGrid Grid;
        internal void Validate(HashSet<string> used){
            Mapping.Check(!string.IsNullOrWhiteSpace(Source)&&Source.Length<=128&&Source==Playback.Clean(Source,128),"Invalid playback source");
            Mapping.Check(Outputs!=null&&Outputs.Length>0&&Outputs.Length<=16,"Invalid playback outputs");
            foreach(var output in Outputs){
                Mapping.Check(output!=null && output.Field!=null && output.Field.StartsWith("Media.",StringComparison.Ordinal),"Expected playback field");
                output.Validate();
                Mapping.Check(used.Add(output.Join),"Playback join collision");
            }
        }
        internal OutputFrame Render(Playback p,string host=null){
            var fields=new Dictionary<string,object>();
            if(p!=null&&p.State!="Idle"&&p.State!="Offline"){
                // Never accept a URL from the sender. Resolve only installed, validated tile hashes.
                int index=Grid==null||string.IsNullOrEmpty(host)?-1:Array.IndexOf(IconIds,p.AppId);
                fields["Media.HasIcon"]=index>=0;
                if(index>=0)fields["Media.Icon"]=Grid.Url(host,index);
                fields["Media.Title"]=p.Title.Length==0?p.App:p.Title;
                // A dedicated app label is optional. Fall back to the detail line on smaller layouts.
                bool hasAppLine=Array.Exists(Outputs,o=>o.Kind=='S'&&o.Field=="Media.App");
                string app=String.Equals(p.App,(string)fields["Media.Title"],StringComparison.OrdinalIgnoreCase)?"":p.App;
                fields["Media.Detail"]=p.Detail.Length==0&&!hasAppLine?app:p.Detail;
                fields["Media.App"]=String.Equals(p.Detail,app,StringComparison.OrdinalIgnoreCase)?"":app;
                fields["Media.State"]=p.State;
                fields["Media.Time"]=p.Time;
                fields["Media.Elapsed"]=p.Elapsed;
                fields["Media.Duration"]=p.Duration;
                fields["Media.Progress"]=p.Percent;
                fields["Media.Timed"]=p.Timed;
                fields["Media.Available"]=true;
                fields["Media.Status"]=p.State+(p.Detail=="Live"?" live":p.Time.Length==0?"":"   "+p.Time);
            }
            var frame=new OutputFrame(Outputs,fields);
            foreach(var o in Outputs)if(o.Kind=='S'){
                if(o.Field=="Media.Icon")continue;
                string s=frame.Values[o.Join];
                // These panels use formatted text. Do not interpret programme names as markup.
                s=s.Replace('\u2019','\'').Replace('\u2014','-').Replace('\u2013','-');
                if(o.Limit>3 && s.Length==o.Limit && fields.ContainsKey(o.Field) &&
                    Convert.ToString(fields[o.Field]).Length>s.Length)s=s.Substring(0,s.Length-3)+"...";
                if(s.Length>0){
                    var b=new StringBuilder(o.Font==0?"":"<FONT face=\"Crestron Sans Pro\" size=\""+o.Font+"\" color=\"#"+(o.Color??"ffffff")+"\">");
                    foreach(char c in s){
                        string part=c=='<'?"&lt;":c=='>'?"&gt;":c=='&'?"&amp;":c>=127?"&#"+(int)c+";":c.ToString();
                        if(b.Length+part.Length>216){b.Append("...");break;}
                        b.Append(part);
                    }
                    s=(o.Font==0?b:b.Append("</FONT>")).ToString();
                }
                frame.Values[o.Join]=s.Length==0?" ":s;
            }
            return frame;
        }
    }
    internal sealed class PlaybackFeed:IDisposable {
        sealed class Sample
        {
            internal readonly Playback Value;
            internal readonly int Received;
            internal Sample(Playback value, int received) { Value = value; Received = received; }
        }

        sealed class Entry { internal volatile Sample Latest; }
        volatile Dictionary<string,Entry> sources=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        readonly UdpClient socket;
        volatile bool disposed;
        internal PlaybackFeed(IEnumerable<string> names){
            foreach(string name in names)sources[name]=new Entry();
        }
        internal PlaybackFeed(IEnumerable<string> names,Action<string> note):this(names){
            if(sources.Count==0)return;
            socket=new UdpClient(new IPEndPoint(IPAddress.Loopback,Playback.Port));
            socket.BeginReceive(Receive, null);
            note("Playback feedback listening on loopback");
        }

        internal void Configure(IEnumerable<string> names)
        {
            // Preserve the latest samples and the listening socket for retained players.
            var prior = sources;
            var next = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
                next[name] = prior.TryGetValue(name, out var entry) ? entry : new Entry();
            sources = next;
        }

        void Receive(IAsyncResult result)
        {
            if (disposed) return;
            try
            {
                IPEndPoint sender = null;
                byte[] data = socket.EndReceive(result, ref sender);
                if (IPAddress.IsLoopback(sender.Address)) Accept(data, Environment.TickCount);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
            if (disposed) return;
            try { socket.BeginReceive(Receive, null); }
            catch (ObjectDisposedException) { }
            catch (SocketException) { Dispose(); }
        }

        internal Action Changed;
        internal bool Accept(byte[] packet,int now){
            try{
                var p=Playback.Decode(packet);
                Entry e;
                if(!sources.TryGetValue(p.Source,out e))return false;
                e.Latest = new Sample(p, now);
                Changed?.Invoke();
                return true;
            }catch(Exception){return false;}
        }
        internal Playback Read(string source,int now) => Read(source,now,out _);
        internal Playback Read(string source,int now,out int remaining){
            remaining=0;
            Entry e;
            if(!sources.TryGetValue(source,out e))return null;
            var sample = e.Latest;
            if(sample==null)return null;
            uint age=unchecked((uint)(now-sample.Received));
            if(age>=8000)return null;
            remaining=8000-(int)age;
            return sample.Value;
        }
        public void Dispose(){disposed=true;if(socket!=null)socket.Close();}
    }
}
