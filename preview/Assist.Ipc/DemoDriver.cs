using System.IO.MemoryMappedFiles;
using System.Text.Json;
using static System.Buffers.Binary.BinaryPrimitives;

namespace RoyAssist.Ipc;

/// <summary>Explicit simulator only. It cannot open or create the production map.
/// Rotation/delta are illustrative and never fed back to a real driver.</summary>
public sealed class DemoDriver : IDisposable
{
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly Thread _thread;
    private readonly byte[] _command = new byte[Wire.CommandBytes];
    private readonly byte[] _frame = new byte[Wire.FrameBytes];
    private readonly ManualResetEventSlim _stop = new();
    private readonly (double[] o, double[] u, double c)[] _joints = new (double[], double[], double)[12];
    private readonly ulong _origin = Wire.GetTickCount64();
    private ulong _serial, _gen = 1;
    private int _disposed;

    private readonly bool gripSets;

    private readonly bool studio;
    private long measurement;
    public volatile bool HoldExample;
    public void PrepareExample() => Interlocked.Exchange(ref measurement, unchecked((long)Wire.GetTickCount64()) + 1500);
    public DemoDriver(Guid channel, bool gripSets = false, bool studio = false)
    {
        this.studio = studio;
        this.gripSets = gripSets;
        using var resource = typeof(DemoDriver).Assembly.GetManifestResourceStream("RoyAssist.Ipc.DemoStandard")!;
        using var json = JsonDocument.Parse(resource);
        var fingers = json.RootElement.GetProperty("fingers");
        for (int i=0; i<4; i++)
        {
            string key = (i<2 ? "left" : "right") + (i%2==0 ? "|ring" : "|pinky");
            var joints = fingers.GetProperty(key).GetProperty("joints");
            for (int j=0; j<3; j++)
            {
                var q = joints.GetProperty((17 + i%2*5 + j).ToString(System.Globalization.CultureInfo.InvariantCulture));
                _joints[3*i+j] = (q.GetProperty("o").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
                    q.GetProperty("u").EnumerateArray().Select(x => x.GetDouble()).ToArray(), q.GetProperty("C").GetDouble());
            }
        }
        _file = MemoryMappedFile.CreateNew(Wire.TestName(channel), Wire.Size);
        try
        {
            _view = _file.CreateViewAccessor(0, Wire.Size);
            Wire.Store(_view, 0, Wire.Magic);
            _thread = new Thread(Loop) { IsBackground = true, Name = "RoyAssist.Simulation" };
            _thread.Start();
        }
        catch { _view?.Dispose(); _file.Dispose(); throw; }
    }

    // Test process observes the *published transport bytes*, not UI model values.
    internal bool ReadCommand(byte[] target)
    {
        if (target.Length != Wire.CommandBytes) throw new ArgumentException(nameof(target));
        return Wire.Snapshot(_view, Wire.CommandSeq, target);
    }

    private void Loop()
    {
        ulong previous = 0;
        while (!_stop.IsSet)
        {
            ulong now = Wire.GetTickCount64();
            if (previous != 0 && now - previous > 400) _gen++;
            previous = now;
            bool live = ReadCommand(_command) && unchecked(now - ReadUInt64LittleEndian(_command)) <= 400;
            ulong revision = live ? ReadUInt64LittleEndian(_command.AsSpan(8)) : 0;
            // The preview demonstrates a set of three squeezes, then an open rest.
            // The original continuous trace remains available for transport regression tests.
            ulong elapsed = now - _origin;
            double phase = gripSets ? (elapsed % 9400 < 5400 ? elapsed % 9400 % 1800 / 1800.0 : 0)
                : elapsed % 2000 / 2000.0;
            double a = Math.Clamp(Math.Min((phase - .18) / .18, (.87 - phase) / .18), 0, 1);
            double fraction = a*a*(3-2*a);
            _serial++;
            for (int hand=0; hand<2; hand++)
            {
                Array.Clear(_frame);
                WriteUInt64LittleEndian(_frame, now);
                WriteUInt64LittleEndian(_frame.AsSpan(8), _gen);
                WriteUInt64LittleEndian(_frame.AsSpan(16), _serial);
                WriteUInt64LittleEndian(_frame.AsSpan(24), revision);
                for (int i=0; i<14; i++) WriteSingleLittleEndian(_frame.AsSpan(48+28*i+12), 1f);
                for (int finger=0; finger<2; finger++)
                {
                    int index=hand*2+finger;
                    if (studio)
                    {
                        long start = Interlocked.Read(ref measurement);
                        long t = unchecked((long)now) - start;
                        double f = start != 0 && t < 10000
                            ? t <= 0 || t >= 9300 ? 0 : t % 3100 / 3100.0
                            : ((elapsed + 450UL * (ulong)index) % 2800) / 2800.0;
                        double r = Math.Clamp(Math.Min((f - .14) / .25, (.86 - f) / .25), 0, 1);
                        fraction = HoldExample ? (index + 1) / 5.0 : r * r * (3 - 2 * r);
                    }
                    var cmd=_command.AsSpan(16+index*Wire.FingerBytes,Wire.FingerBytes);
                    bool active=revision!=0 && ReadUInt64LittleEndian(cmd)==_gen;
                    double peak=0;
                    for (int j=0; j<3; j++)
                    {
                        var (o,u,c) = _joints[index*3+j];
                        double theta = c*fraction;
                        var pose = _frame.AsSpan(48 + 28*(3 + finger*5 + j) + 12,16);
                        JointPose(pose,o,u,theta);
                        if (active) peak = Math.Max(peak,Math.Abs(ExampleDelta(theta,cmd,j)));
                    }
                    WriteDoubleLittleEndian(_frame.AsSpan(32 + 8*finger), peak);
                }
                // The simulator supplies already-smooth samples. No correction feedback.
                _frame.AsSpan(48,392).CopyTo(_frame.AsSpan(440));
                Wire.Publish(_view,Wire.FrameSeq + hand*(Wire.FrameBytes+8),_frame);
            }
            _stop.Wait(10);
        }
    }

    static void JointPose(Span<byte> dst,double[] q,double[] u,double theta)
    {
        double t=theta*Math.PI/360, s=Math.Sin(t), c=Math.Cos(t);
        double w=q[0],x=q[1],y=q[2],z=q[3],a=u[0],b=u[1],d=u[2];
        WriteSingleLittleEndian(dst, (float)(w*c-s*(x*a+y*b+z*d)));
        WriteSingleLittleEndian(dst[4..], (float)(x*c+s*(w*a+y*d-z*b)));
        WriteSingleLittleEndian(dst[8..], (float)(y*c+s*(w*b+z*a-x*d)));
        WriteSingleLittleEndian(dst[12..], (float)(z*c+s*(w*d+x*b-y*a)));
    }

    // Only for displaying a simulated response on synthetic traces: the actual
    // product always uses the existing C++ driver to calculate the correction.
    static double ExampleDelta(double theta, ReadOnlySpan<byte> cmd, int j)
    {
        static double Fade(double v) { v=Math.Clamp(v,0,1); return v*v*(3-2*v); }
        var joint=cmd[(32+j*80)..];
        double c=ReadDoubleLittleEndian(joint[56..]), n=2*ReadDoubleLittleEndian(joint[64..]), t=ReadDoubleLittleEndian(joint[72..]);
        double a=.0004*ReadUInt64LittleEndian(cmd[24..])*c, b=.0016*ReadUInt64LittleEndian(cmd[8..])*c;
        if (!(c>0 && n>0 && t>0)) return 0;
        double x=theta;
        if (theta>0 && theta<3*a) x=Math.Max(0,1.5*(theta-a));
        else if (theta>c-3*b && theta<c) x=c-Math.Max(0,1.5*(c-theta-b));
        double add=t-c>n ? Fade((x-n)/n)*Math.Min(Math.Max(0,t-x),Math.Max(0,x)*Math.Clamp(t/c-1,0,1))
            *Fade((x/c-.2)/.4) : 0;
        add=Math.Min(add,2.5*Math.Max(0,x-Math.Min(.4*c,.2*t)));
        ulong packed=ReadUInt64LittleEndian(cmd[16..]);
        double level=packed&65535, limit=packed>>16==0 ? 10 : (packed>>16)&65535;
        double gain=packed>>16==0 ? 100 : packed>>32;
        double boost=.01*level*add;
        if (gain>100 || level>100)
            boost=Math.Min(Math.Max(0,Math.Min(180,c+limit)-x),boost+
                .01*(gain-100)*Math.Max(0,x)*Fade((x-n)/n)*Math.Min(1,.01*level));
        return Math.Clamp(x-theta+boost,-Math.Min(10,limit),limit);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed,1)!=0) return;
        _stop.Set();
        _thread.Join();
        Wire.Store(_view,0,0);
        _view.Dispose();
        _file.Dispose();
        _stop.Dispose();
    }
}
