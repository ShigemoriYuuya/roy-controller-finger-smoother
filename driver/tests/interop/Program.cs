// Adapted from Roy Assist IPC tests. Copyright (c) 2026 ShigetaMorio, MIT.
using System.Diagnostics;
using RoyAssist.Core;
using RoyAssist.Ipc;

static void Check(bool ok,string name)
{
    if(!ok) throw new Exception("FAIL: "+name);
    Console.WriteLine("PASS "+name);
}
if (args is ["--native",var native] && Path.GetFileName(native).Equals("preview_peer.exe",StringComparison.OrdinalIgnoreCase))
{
    var token=Guid.NewGuid();
    var start=new ProcessStartInfo(native,token.ToString("N")) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true };
    using var child=Process.Start(start) ?? throw new Exception("Native peer did not start");
    Check(child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()=="READY","independent native process");
    try
    {
        // Check the actual managed receive tap without selecting a finger or initiating calibration.
        // Send no ON command until this session is disposed. The peer rejects unexpected ON bytes.
        string root=Path.Combine(AppContext.BaseDirectory, "sim-" + token.ToString("N"));
        Directory.CreateDirectory(root);
        using(var session=new SessionController(Path.Combine(root,"settings.json"),()=>AlphaTransport.ForTest(token)))
        {
            var seen=new int[2];
            session.Observation=(hand,time,gen,serial,version,ring,pinky)=>
            {
                if (time>0 && serial>0 && gen==1 && ring.Length==3 && pinky.Length==3 &&
                    ring.All(double.IsFinite) && pinky.All(double.IsFinite))
                    Interlocked.Increment(ref seen[hand]);
            };
            Check(SpinWait.SpinUntil(()=>Volatile.Read(ref seen[0])>1 && Volatile.Read(ref seen[1])>1,2500)
                && session.Snapshot.Rows.All(r=>!r.Applied && !r.Settings.Selected)
                && session.ObservationErrors==0, "OFF/unselected: native R1 to managed observation on both hands");
            Check(session.Close(), "isolated session close");
        }

        using var transport=AlphaTransport.ForTest(token);
        const ulong flag=0x1234567800010203;
        FingerCommand?[] commands=new FingerCommand?[4];
        for(int i=0; i<4; i++)
        {
            var joints=new Joint[3];
            for(int j=0;j<3;j++)
            {
                var c=50+3*i+j;
                joints[j]=new Joint([1,0,0,0],[1,0,0],c,1+.25*j,c+10);
            }
            commands[i]=new FingerCommand(1,25+i,50+i,70+i,joints);
        }
        int[] ids=[0,1,16,17,18,19,20,21,22,23,24,25,29,30];
        var received=new bool[2];
        var sw=Stopwatch.StartNew();
        while(sw.Elapsed.TotalSeconds<3 && !received.All(b=>b))
        {
            if(!transport.TryWrite(new Command(Wire.GetTickCount64(),flag,commands))) break;
            Thread.Sleep(8);
            for(int h=0;h<2;h++)
            {
                if(received[h] || !transport.TryRead((Hand)h,out var f) || f.Revision!=flag) continue;
                Check(f.Gen==1 && f.Hand==(Hand)h && f.Serial>0,"C++ frame hand, serial, generation and 64-bit revision");
                for(int i=0;i<14;i++)
                {
                    for(int j=0;j<3;j++)
                    {
                        double p=100*h+ids[i]+j*.25;
                        if(f.Raw[i][j]!=p || f.Sent[i][j]!=-p) throw new Exception("pose order mismatch");
                    }
                    if(Math.Abs(f.Sent[i][3]-.965925826)>1e-6 || Math.Abs(f.Raw[i][4]-.173648178)>1e-6)
                        throw new Exception("rotation encoding mismatch");
                }
                Check(f.Delta[0]>1 && f.Delta[1]>1 && f.Delta[0]!=f.Delta[1],"C++ bend and both deltas");
                received[h]=true;
            }
        }
        Check(received.All(b=>b),"C++ reply: both hands, raw/sent, 14 bone indices");

        // Stop producing heartbeats. A revision echo alone must not allow the
        // previously enabled generation to resume after the driver's timeout.
        Thread.Sleep(480);
        Check(SpinWait.SpinUntil(() => transport.TryRead(Hand.Right,out var f) &&
              f.Gen>1 && f.Revision==0 && f.Delta.All(d=>d==0),1200),
              "C++ heartbeat expiry cleared correction and advanced generation");
        Check(transport.TryWrite(new Command(Wire.GetTickCount64(),flag,commands)) &&
              SpinWait.SpinUntil(() => transport.TryRead(Hand.Right,out var f) &&
                  f.Gen>1 && f.Revision==flag && f.Delta.All(d=>d==0),350),
              "C++ stale generation blocked after heartbeat recovery");
    }
    finally
    {
        if(!child.WaitForExit(12000)) throw new TimeoutException("Native peer timeout");
        Console.Write(child.StandardOutput.ReadToEnd());
        Check(child.ExitCode==0,"C++ full command and shutdown OFF");
    }
}
else throw new ArgumentException("Expected --native <path to locally built preview_peer.exe>");
