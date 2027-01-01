// Copyright (c) 2027 Neil Colvin. See LICENSE.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using TouchpanelDirect.Runtime;

internal static class AsyncCipTests
{
    private sealed class Wire : MemoryStream
    {
        internal readonly Queue<byte> Input = new Queue<byte>();
        internal readonly List<byte[]> Output = new List<byte[]>();
        internal TaskCompletionSource<bool> Writer, Reader;
        internal int Calls;
        internal bool Fail;
        public override int Read(byte[] b,int i,int n) => throw new Exception("sync read");
        public override void Write(byte[] b,int i,int n) => throw new Exception("sync write");
        public override async Task<int> ReadAsync(byte[] b,int i,int n,CancellationToken token)
        {
            Calls++;
            if (Reader != null) await Reader.Task;
            if (Input.Count==0) return 0;
            b[i]=Input.Dequeue();
            return 1;
        }
        public override async Task WriteAsync(byte[] b,int i,int n,CancellationToken token)
        {
            if (Writer!=null) await Writer.Task;
            if (Fail) throw new IOException("forced write failure");
            Output.Add(b.Skip(i).Take(n).ToArray());
        }
        protected override void Dispose(bool disposing)
        {
            Reader?.TrySetResult(true);
            Writer?.TrySetResult(true);
            base.Dispose(disposing);
        }
    }
    internal static async Task Run()
    {
        void Check(bool ok){if(!ok)throw new Exception("async CIP assertion");}
        var site = new Installation("192.0.2.1", 101, "Room", "Player", 0, null, null,
            """{"Version":1,"Name":"Handset","MainJoin":215,"StatusJoin":11,"Bindings":[{"Input":"D1","Press":"Right"}]}""");
        var peers=PanelSpec.LoadPlatform(site,
            """[{"Kind":"TSR-302","Address":"192.0.2.5","IpId":"35","RfId":"05","Room":101,"ProfileJson":"{\"Version\":1,\"Name\":\"Handset\",\"MainJoin\":215,\"StatusJoin\":11,\"Bindings\":[{\"Input\":\"D1\",\"Press\":\"Right\"}]}"}]""");
        var signal=new FeedbackSignal();
        var other=new FeedbackSignal();
        var first=signal.Pending;
        signal.Notify();
        signal.Notify();
        Check(first.IsCompleted && ReferenceEquals(first,signal.Pending) && !other.Pending.IsCompleted);
        signal.Consume();
        Check(!signal.Pending.IsCompleted);
        Console.WriteLine("PASS feedback bursts coalesce independently for each connection");
        using var feed=new PlaybackFeed(new[]{"Player"});
        feed.Changed=other.Notify;
        int start=int.MaxValue-20;
        var playing=new MediaFeedback.Playback { Source="Player", State="Playing", Title="Show" };
        Check(feed.Accept(playing.Encode(),start) && other.Pending.IsCompleted);
        Check(feed.Read("Player",unchecked(start+7999),out var remaining)!=null && remaining==1);
        Check(feed.Read("Player",unchecked(start+8000),out remaining)==null && remaining==0);
        Console.WriteLine("PASS playback signals immediately and schedules expiry across tick rollover");
        using var wire = new Wire();
        var session=CipSession.ForGateway(wire,_=>{},peers);
        void Add(params byte[] data){foreach(byte x in data)wire.Input.Enqueue(x);}
        Add(10,0,11,0,0x35,0,0,0,0,0,0,0,0,0);
        wire.Writer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var signed=session.ConnectAsync();
        Check(!signed.IsCompleted && wire.Calls==0);
        wire.Writer.SetResult(true);
        await signed.WaitAsync(TimeSpan.FromSeconds(2));
        Check(wire.Output.Count==2 && wire.Output[0][0]==15 && wire.Output[1][0]==2 && wire.Calls==14);
        Console.WriteLine("PASS async sign-on awaits the first write and accepts single-byte fragments");
        wire.Reader=new(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTime Later()=>DateTime.UtcNow.AddSeconds(5);
        var startTime=DateTime.UtcNow;
        session.Schedule(Later());
        session.Schedule(startTime);
        Check(session.NextFeedback==startTime);
        session.BeginFeedback();
        Check(session.NextFeedback==DateTime.MaxValue);
        var quiet=session.WaitForInputAsync(signal,Later());
        await Task.Delay(230);
        Check(!quiet.IsCompleted && wire.Calls==15);
        signal.Notify();
        Check(!await quiet.WaitAsync(TimeSpan.FromSeconds(1)));
        signal.Notify();
        Check(!await session.WaitForInputAsync(signal,Later()).WaitAsync(TimeSpan.FromSeconds(1)));
        var due=session.WaitForInputAsync(signal,DateTime.UtcNow.AddMilliseconds(70));
        Check(!due.IsCompleted && !await due.WaitAsync(TimeSpan.FromSeconds(1)) && wire.Calls==15);
        Check(!signal.Pending.IsCompleted);
        Console.WriteLine("PASS quiet session sleeps, honors pending and concurrent signals and wakes at one deadline");
        Add(13,0,2,0,0);
        wire.Reader.SetResult(true);
        Check(await session.WaitForInputAsync(signal,Later()).WaitAsync(TimeSpan.FromSeconds(1)));
        wire.Writer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var response=session.ReadAsync();
        Check(!response.IsCompleted && wire.Output.Count==2);
        wire.Writer.SetResult(true);
        await response.WaitAsync(TimeSpan.FromSeconds(2));
        Check(wire.Output.Last().SequenceEqual(new byte[]{14,0,2,0,0}));
        Console.WriteLine("PASS one pending read across feedback turns and heartbeat completion after awaited write");
        wire.Fail=true;
        Add(13,0,0);
        try{await session.ReadAsync();throw new Exception("accepted write failure");}catch(IOException){}
        wire.Fail=false;
        wire.Reader=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(!await session.WaitForInputAsync(signal,DateTime.UtcNow));
        await session.FinishAsync().WaitAsync(TimeSpan.FromSeconds(1));
        Check(wire.Reader.Task.IsCompleted);
        Console.WriteLine("PASS failed CIP write propagated and outstanding read settled at shutdown");
    }
}
