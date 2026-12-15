using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using RoyAssist.Core;
using static System.Buffers.Binary.BinaryPrimitives;

namespace RoyAssist.Ipc;

// Wire layouts are little endian on Windows x64; see pinky-lab/alpha/driver.hpp.
internal static class Wire
{
    internal const string RealName = @"Local\RoySmootherPublicPreviewAlphaV1";
    internal const int Size = 2800, CommandSeq = 8, CommandBytes = 1104, FingerBytes = 272;
    internal const int FrameSeq = 1120, FrameBytes = 832, Frames = 2, Bones = 14;
    internal const long Magic = 0xA103;
    internal static string TestName(Guid id) => id == Guid.Empty
        ? throw new ArgumentException("A nonempty test channel ID is required", nameof(id))
        : @"Local\RoyAssistOwner3Test_" + id.ToString("N");
    [DllImport("kernel32.dll")] internal static extern ulong GetTickCount64();

    // AR/RAM publication uses exactly one writer and a full fence on both sides
    // of the payload. Never spin waiting for the other process to finish.
    internal static unsafe long Load(MemoryMappedViewAccessor view, int offset)
    {
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        try { return Interlocked.CompareExchange(ref *(long*)(p + view.PointerOffset + offset), 0, 0); }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    internal static unsafe void Store(MemoryMappedViewAccessor view, int offset, long value)
    {
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        try { Interlocked.Exchange(ref *(long*)(p + view.PointerOffset + offset), value); }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    internal static void Publish(MemoryMappedViewAccessor view, int seqPos, byte[] data)
    {
        long odd = Load(view, seqPos) | 1L;
        Store(view, seqPos, odd);
        view.WriteArray(seqPos + 8, data, 0, data.Length);
        // A failed write deliberately leaves the slot odd and thus invalid.
        Store(view, seqPos, unchecked(odd + 1));
    }

    internal static bool Snapshot(MemoryMappedViewAccessor view, int seqPos, byte[] data)
    {
        long s = Load(view, seqPos);
        return s != 0 && (s & 1) == 0 &&
               view.ReadArray(seqPos + 8, data, 0, data.Length) == data.Length &&
               Load(view, seqPos) == s;
    }

    internal static bool Encode(Command cmd, byte[] data)
    {
        Array.Clear(data);
        WriteUInt64LittleEndian(data, cmd.Time);
        if (cmd.Revision == 0) return true;
        if (cmd.Fingers is not { Length: 4 }) return false;
        WriteUInt64LittleEndian(data.AsSpan(8), cmd.Revision);
        for (int i = 0; i < 4; i++)
        {
            if (cmd.Fingers[i] is not {} f) continue;
            if (f.Gen == 0 || (uint)f.DeadZone > 100 || (uint)f.Level > 300 || (uint)f.Limit > 45 || f.Sensitivity is < 100 or > 300 ||
                ((i & 1) == 0 && (f.Level > 100 || f.Limit != 10 || f.Sensitivity != 100)) ||
                (uint)f.Open > 100 || f.Joints is not { Length: 3 }) return false;
            var dst = data.AsSpan(16 + FingerBytes * i, FingerBytes);
            WriteUInt64LittleEndian(dst, f.Gen);
            WriteUInt64LittleEndian(dst[8..], (ulong)f.DeadZone);
            // Preserve the old wire value for legacy settings. Old drivers reject extended values.
            ulong packed = (uint)f.Level;
            if (f.Limit != 10 || f.Sensitivity != 100)
                packed |= ((ulong)f.Limit << 16) | ((ulong)f.Sensitivity << 32);
            WriteUInt64LittleEndian(dst[16..], packed);
            WriteUInt64LittleEndian(dst[24..], (ulong)f.Open);
            for (int j = 0; j < 3; j++)
            {
                Joint? x = f.Joints[j];
                if (x is null || x.O is not {Length:4} || x.U is not {Length:3} ||
                    !(x.C > 0 && x.C < 180 && x.Sigma > 0 && x.Sigma <= 180 &&
                      x.Target > 0 && x.Target <= 180)) return false;
                var joint = dst.Slice(32 + j * 80, 80);
                for (int k = 0; k < 7; k++)
                {
                    double v = k < 4 ? x.O[k] : x.U[k - 4];
                    if (!double.IsFinite(v)) return false;
                    WriteDoubleLittleEndian(joint[(8*k)..], v);
                }
                WriteDoubleLittleEndian(joint[56..], x.C);
                WriteDoubleLittleEndian(joint[64..], x.Sigma);
                WriteDoubleLittleEndian(joint[72..], x.Target);
            }
        }
        return true;
    }

    internal static double[][] Pose(byte[] b, int offset)
    {
        var pose = new double[Bones][];
        for (int i=0; i<Bones; i++)
        {
            pose[i] = new double[7];
            for (int j=0; j<7; j++, offset+=4)
                pose[i][j] = ReadSingleLittleEndian(b.AsSpan(offset));
        }
        return pose;
    }
}

public sealed class AlphaTransport : IAlphaTransport
{
    private readonly object _sync = new();
    private readonly ulong[] _seen = new ulong[2];
    private readonly byte[] _cmd = new byte[Wire.CommandBytes], _frame = new byte[Wire.FrameBytes];
    private Mutex? _owner;
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;

    public AlphaTransport() => throw new NotSupportedException("Choose an explicit Owner.3 or isolated test channel.");
    public static AlphaTransport ForOwnerPreview() => new(Wire.RealName);
    public static AlphaTransport ForTest(Guid channel) => new(Wire.TestName(channel));

    private AlphaTransport(string name)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Alpha 0.2A requires Windows x64");
        try
        {
            _owner = new Mutex(false, name + "GUI", out bool mine);
            if (!mine) throw new IOException("別の設定画面がドライバーに接続中です。");
            _file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
            _view = _file.CreateViewAccessor(0, Wire.Size, MemoryMappedFileAccess.ReadWrite);
            if (Wire.Load(_view, 0) != Wire.Magic) throw new IOException("ドライバーが停止中か、形式が異なります。");
            Off(_view);
        }
        catch { Release(); throw; }
    }

    public bool TryRead(Hand hand, out InputFrame frame)
    {
        frame = null!;
        int h = (int)hand;
        lock (_sync)
        {
            if ((uint)h >= Wire.Frames || _view is null || Wire.Load(_view, 0) != Wire.Magic) return false;
            int seq = Wire.FrameSeq + h * (Wire.FrameBytes + 8);
            if (!Wire.Snapshot(_view, seq, _frame) || Wire.Load(_view, 0) != Wire.Magic) return false;
            ulong t = ReadUInt64LittleEndian(_frame), now = Wire.GetTickCount64();
            ulong serial = ReadUInt64LittleEndian(_frame.AsSpan(16));
            if (serial <= _seen[h] || t > now || now-t > 400) return false;
            _seen[h] = serial;
            frame = new InputFrame(hand, t, ReadUInt64LittleEndian(_frame.AsSpan(8)), serial,
                ReadUInt64LittleEndian(_frame.AsSpan(24)),
                [ReadDoubleLittleEndian(_frame.AsSpan(32)), ReadDoubleLittleEndian(_frame.AsSpan(40))],
                Wire.Pose(_frame, 48), Wire.Pose(_frame, 440));
            return true;
        }
    }

    public bool TryWrite(Command command)
    {
        lock (_sync)
        {
            if (_view is null || Wire.Load(_view, 0) != Wire.Magic) return false;
            if (!Wire.Encode(command, _cmd))
            {
                Off(_view);
                return false;
            }
            Wire.Publish(_view, Wire.CommandSeq, _cmd);
            return Wire.Load(_view, 0) == Wire.Magic;
        }
    }

    private void Off(MemoryMappedViewAccessor view)
    {
        Array.Clear(_cmd);
        WriteUInt64LittleEndian(_cmd, Wire.GetTickCount64());
        Wire.Publish(view, Wire.CommandSeq, _cmd);
    }

    private void Release()
    {
        _view?.Dispose(); _view = null;
        _file?.Dispose(); _file = null;
        _owner?.Dispose(); _owner = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            try { if (_view is not null && Wire.Load(_view, 0) == Wire.Magic) Off(_view); }
            finally { Release(); }
        }
    }
}
