// File: gui/SharedMemoryClient.cs
using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace FingerSmootherGui;

public sealed class SharedMemoryClient : IDisposable
{
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private uint _evenRevision = 2;

#if ROY_PREVIEW
    internal event Action? SmoothingChanged;
#endif
    public SharedMemoryClient()
    {
        // C++ shared_config.hpp との構造体サイズ完全一致を保証
        if (Marshal.SizeOf<SharedConfigPayload>() != SharedConfigConstants.PayloadSize)
        {
            throw new InvalidOperationException(
                $"SharedConfigPayload size mismatch: {Marshal.SizeOf<SharedConfigPayload>()} != {SharedConfigConstants.PayloadSize}");
        }
        if (Marshal.SizeOf<DriverStatusBlock>() != SharedConfigConstants.StatusSize)
        {
            throw new InvalidOperationException(
                $"DriverStatusBlock size mismatch: {Marshal.SizeOf<DriverStatusBlock>()} != {SharedConfigConstants.StatusSize}");
        }

        _mmf = MemoryMappedFile.CreateOrOpen(
            SharedConfigConstants.MemoryName,
            SharedConfigConstants.TotalSize,
            MemoryMappedFileAccess.ReadWrite);
        _accessor = _mmf.CreateViewAccessor(0, SharedConfigConstants.TotalSize, MemoryMappedFileAccess.ReadWrite);

        // 既存リビジョンを引き継ぎ、必ず偶数に揃える
        uint existingMagic = _accessor.ReadUInt32(0);
        uint existingRev = _accessor.ReadUInt32(SharedConfigConstants.RevisionOffset);
        if (existingMagic == SharedConfigConstants.Magic && existingRev >= 2)
        {
            _evenRevision = (existingRev & 1u) != 0 ? existingRev + 1u : existingRev;
        }
    }

    // Seqlock方式でオフセット 0..255 のみを書き込み（256..267 のドライバーステータスには一切触れない）
    public void PushConfig(ConfigJsonModel model)
    {
        uint oddRev = _evenRevision + 1u;
        uint nextEvenRev = _evenRevision + 2u;
        if (nextEvenRev < 2u)
        {
            oddRev = 3u;
            nextEvenRev = 4u;
        }

        // 1. 奇数リビジョンを立てて「書き込み中」を宣言
        _accessor.Write(SharedConfigConstants.RevisionOffset, oddRev);
        Thread.MemoryBarrier();

        // 2. ペイロード本体（0..255）を奇数リビジョン付きで書き込み
        var payload = model.ToPayload(oddRev);
        _accessor.Write(0, ref payload);
        Thread.MemoryBarrier();

        // 3. 偶数リビジョンへ確定
        _accessor.Write(SharedConfigConstants.RevisionOffset, nextEvenRev);
        _evenRevision = nextEvenRev;
#if ROY_PREVIEW
        SmoothingChanged?.Invoke();
#endif
    }

    public DriverStatusBlock ReadDriverStatus()
    {
        _accessor.Read(SharedConfigConstants.StatusOffset, out DriverStatusBlock status);
        return status;
    }

    public void Dispose()
    {
        _accessor.Dispose();
        _mmf.Dispose();
    }
}
