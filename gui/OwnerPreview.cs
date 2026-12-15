#if ROY_OWNER_PREVIEW
using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FingerSmootherGui;

// There is no implicit launch mode. Test runs must never acquire the device
// singleton or reuse settings, and a failed device connection is not a demo.
internal static class PreviewOptions
{
    public static Guid Channel { get; private set; }
    public static bool Isolated => Channel != Guid.Empty;
    public static bool Demo { get; private set; }
    public static bool TestRecord { get; private set; }
    public static string Settings { get; private set; } = "";
    public static string Instance => @"Local\RoyFingerSmootherOwner3_" +
        (Isolated ? Channel.ToString("N") : "Device");

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateNewDirectory(string path, IntPtr security);

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInformation
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(40)] public uint Links;
    }

    // A zero-access metadata handle can verify link count even when a scanner
    // denies data reads. Actual read retries and protected mode belong to Load.
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle OpenMetadata(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    public static bool Configure(string[] args)
    {
        string? root;
        if (args is ["--preview-demo"] or ["--preview-demo", "--preview-root", _])
        {
            Demo = true;
            Channel = Guid.NewGuid();
            root = args.Length == 3 ? args[2] :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RoyAssistDemo3-" + Channel.ToString("N"));
        }
#if !ROY_OWNER_DEMO_ONLY
        else if (args is ["--quit"] or ["--preview-device", "--quit"]) return true;
        else if (args is ["--preview-device"] or ["--preview-device", "--minimized"])
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            root = Path.Combine(local, "RoyFingerSmootherPublicPreview");
            foreach (string mutex in new[] { @"Local\RoyFingerSmootherOwnerPreview_Device_Single", @"Local\RoyFingerSmootherSingleInstance" })
            {
                try
                {
                    if (System.Threading.Mutex.TryOpenExisting(mutex, out var other))
                    {
                        other.Dispose();
                        return false;
                    }
                }
                catch (Exception) { return false; }
            }
        }
        else if (args is ["--owner-ipc-test", var id, ..] && id.Length == 32 &&
                 Guid.TryParseExact(id, "N", out var channel) && channel != Guid.Empty &&
                 id == channel.ToString("N"))
        {
            Channel = channel;
            if (args is [_, _, "--quit"]) return true;
            if (args is not [_, _, "--preview-root", var target, ..]) return false;
            var flags = args.Skip(4).ToArray();
            if (flags.Any(x => x is not ("--owner-test-record" or "--minimized")) ||
                flags.Distinct().Count() != flags.Length) return false;
            TestRecord = flags.Contains("--owner-test-record");
            root = target;
        }
#endif
        else return false;

        try
        {
            if (!Path.IsPathFullyQualified(root) || !char.IsAsciiLetter(root[0]) ||
                root[1] != ':' || root.AsSpan(2).Contains(':') || root.Contains('~')) return false;
            Settings = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (new DriveInfo(Settings).DriveType != DriveType.Fixed || !SafeDirectory()) return false;
            // Atomic leaf creation, with an existing, local, non-linked parent.
            if (Isolated && !CreateNewDirectory(Settings, IntPtr.Zero)) return false;
            return SafeDirectory() && SafeFiles();
        }
        catch (Exception) { return false; }
    }

    internal static bool SafeDirectory()
    {
        for (string? p = Settings; p != null; p = Path.GetDirectoryName(p))
        {
            string part = Path.GetFileName(p);
            if (part.TrimEnd(' ', '.') != part) return false;
            string lower = part.ToLowerInvariant();
            if (lower is "royfingersmoother" or "roycontrollerfix" or "royfingersmootherpreview" ||
                lower.StartsWith("roy-controller-finger-smoother", StringComparison.Ordinal) ||
                lower == "royfingersmootherownerpreview" || lower == "royfingersmootherowner3" || (Isolated && lower == "royfingersmootherpublicpreview")) return false;
            try
            {
                if ((File.GetAttributes(p) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                    FileAttributes.Directory) return false;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }

    internal static bool SafeFiles()
    {
        foreach (string file in new[] { "config.json", "config.bak.json", "gui.log", "gui.log.old", "roy_finger_smoother.vrmanifest", "Research",
            // Dynamic .<guid>.bad and .json.<guid>.tmp use FileMode.CreateNew, never reuse a path.
            "assist.json", "assist.bad", "ring_pinky_assist.prototype.json" })
        {
            string path = Path.Combine(Settings, file);
            try
            {
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReparsePoint) != 0) return false;
                if (file == "Research") continue;
                const uint openReparsePoint = 0x00200000;
                using var handle = OpenMetadata(path, 0, FileShare.ReadWrite | FileShare.Delete,
                    IntPtr.Zero, FileMode.Open, openReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return true;
    }
}

public partial class App
{
    private static string SingleInstanceMutexName => PreviewOptions.Instance + "_Single";
    private static string ActivateEventName => PreviewOptions.Instance + "_Activate";
    private static string QuitEventName => PreviewOptions.Instance + "_Quit";
    private static string ResultMapName => PreviewOptions.Instance + "_Result";
    private MemoryMappedFile? resultMap;
    private MemoryMappedViewAccessor? result;

    // The requester waits for this exact process and a clean end-of-recording
    // result. No polling other runs, no kill on timeout. -1 means no receipt.
    private void PublishOwnerProcess()
    {
        resultMap = MemoryMappedFile.CreateNew(ResultMapName, 8);
        result = resultMap.CreateViewAccessor();
        result.Write(4, -1);
        result.Write(0, Environment.ProcessId);
    }

    private static int RequestOwnerExit()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(ResultMapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 8, MemoryMappedFileAccess.Read);
            using var process = Process.GetProcessById(view.ReadInt32(0));
            // Retain the process handle before signalling. Otherwise a quick
            // shutdown can retire the PID before ExitCode opens it again.
            _ = process.SafeHandle;
            if (process.Id == Environment.ProcessId ||
                !string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                !SignalNamedEvent(QuitEventName) || !process.WaitForExit(15000)) return 3;
            int code = view.ReadInt32(4);
            return code >= 0 && code == process.ExitCode ? code : 3;
        }
        catch (Exception) { return 3; }
    }
}
#endif
