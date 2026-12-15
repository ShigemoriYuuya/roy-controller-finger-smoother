// File: gui/SharedConfig.cs
using System.Runtime.InteropServices;

namespace FingerSmootherGui;

// C++ shared_config.hpp (#pragma pack(push, 4)) と完全一致する Blittable 構造体
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct FingerParamBlock
{
    public uint Enabled;
    public float MinCutoff;
    public float Beta;
    public float DCutoff;
    public float DeadzoneDeg;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct HandConfigBlock
{
    public FingerParamBlock Thumb;
    public FingerParamBlock Index;
    public FingerParamBlock Middle;
    public FingerParamBlock Ring;
    public FingerParamBlock Pinky;
    public FingerParamBlock Aux;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SharedConfigPayload
{
    public uint Magic;
    public uint MasterEnabled;
    public uint LinkLeftRight;
    public uint ConfigRevision;
    public HandConfigBlock Left;
    public HandConfigBlock Right;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DriverStatusBlock
{
    public uint DriverHeartbeat;
    public uint SkeletonHookHits;
    public uint HookedInterfaceMask;
}

public static class SharedConfigConstants
{
#if ROY_OWNER_PREVIEW
    public static string MemoryName => PreviewOptions.Isolated
        ? @"Local\RoyFingerSmootherOwner3Test_" + PreviewOptions.Channel.ToString("N")
        : @"Local\RoyFingerSmootherPublicPreviewConfigV1";
#elif ROY_PREVIEW
    public static string MemoryName => PreviewOptions.Demo
        ? @"Local\RoyFingerSmootherPreviewTest_" + PreviewOptions.Channel.ToString("N")
        : @"Local\RoyFingerSmootherPreviewConfigV1";
#else
    public const string MemoryName = "Local\\RoyFingerSmootherConfigV1";
#endif
    public const uint Magic = 0x46534D31; // "FSM1"
    public const int PayloadSize = 256;
    public const int RevisionOffset = 12;
    public const int StatusOffset = 256;
    public const int StatusSize = 12;
    public const int TotalSize = 268;
}
