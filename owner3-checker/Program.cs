using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

static class Preflight
{
    const string Stable = "roy_finger_smoother", Owner = Stable + "_owner3";
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly string[] Hist = ["runtime", "config", "log"];
    static string step = "usage";

    static int Main(string[] a)
    {
        try {
            Need(OperatingSystem.IsWindows() && Environment.Is64BitProcess);
            if (a is ["context"]) {
                Context();
                Console.WriteLine("""{"ReadOnly":true,"ContextMatch":true,"Scope":"current process only; not readiness"}""");
                return 0;
            }
            Need(a.Length is 6 or 7 && a[0] == "compare");
            Compare(a[1], a[2], a[3], a[4], a[5], a.Length == 7 ? a[6] : "");
            return 0;
        } catch {
            Console.Error.WriteLine($"STOP ({step}): invalid, ambiguous or changed. Do not proceed.");
            return 2;
        }
    }

    static void Need(bool yes) { if (!yes) throw new InvalidDataException(); }
    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    static string Digest(string p) { using var f = File.OpenRead(p); return Convert.ToHexString(SHA256.HashData(f)); }
    static bool Rx(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static string Local(string v)
    {
        Need(Rx(v, @"^[a-z]:[\\/]") && !Rx(v, "[\\x00-\\x1F<>\"|?*]") && !v[2..].Contains(':'));
        string s = v.Replace('/','\\').TrimEnd('\\');
        Need(s.Length > 3);
        foreach (var part in s[3..].Split('\\'))
            Need(part.Length > 0 && !Rx(part, @"(^\s|[.\s]$|~\d|^(con|aux|prn|nul|lpt\d|com\d)(\.|$))"));
        return Path.GetFullPath(s);
    }

    // Also compare resolved DOS path and reject hard-linked files; never follow a reparse point.
    static void Plain(string path, bool directory)
    {
        var root = Path.GetPathRoot(path)!;
        Need(new DriveInfo(root).DriveType == DriveType.Fixed);
        string walk = root;
        foreach (var part in path[root.Length..].Split('\\')) {
            walk = Path.Combine(walk, part);
            Need((File.GetAttributes(walk) & FileAttributes.ReparsePoint) == 0);
        }
        using var h = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        Need(!h.IsInvalid);
        Need(FileInfoByHandle(h, out var info));
        Need((info.Attr & 0x400) == 0 && ((info.Attr & 0x10) != 0) == directory && (directory || info.Links == 1));
        var b = new StringBuilder(32768);
        uint n = GetFinalPathNameByHandleW(h, b, (uint)b.Capacity, 0);
        Need(n > 4 && n < b.Capacity && CI.Equals(b.ToString(), @"\\?\" + path));
    }

    static void Keys(JsonElement e, int depth=0)
    {
        Need(depth <= 31);
        if (e.ValueKind == JsonValueKind.Object) {
            var keys = new HashSet<string>(CI);
            foreach (var p in e.EnumerateObject()) { Need(keys.Add(p.Name)); Keys(p.Value, depth+1); }
        } else if (e.ValueKind == JsonValueKind.Array)
            foreach (var x in e.EnumerateArray()) Keys(x, depth+1);
    }

    static (JsonElement obj, string hash) Read(string p)
    {
        Plain(p, false);
        using var f = File.OpenRead(p);
        Need(f.Length <= 1048576);
        byte[] bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        using var d = JsonDocument.Parse(Utf8.GetString(bytes));
        Need(d.RootElement.ValueKind == JsonValueKind.Object);
        Keys(d.RootElement);
        return (d.RootElement.Clone(), Hash(bytes));
    }

    static (Dictionary<string,string[]> fields, string hash) Snapshot(string p)
    {
        Need(CI.Equals(Path.GetExtension(p), ".json"));
        var (o,h) = Read(p);
        Need(o.GetProperty("jsonid").GetString() == "vrpathreg" && o.GetProperty("version").GetInt32() == 1 && o.EnumerateObject().Count() == 6);
        var result = new Dictionary<string,string[]>();
        foreach (var field in Hist.Append("external_drivers")) {
            var e = o.GetProperty(field);
            bool external = field == "external_drivers";
            var values = new List<string>();
            if (!(external && e.ValueKind == JsonValueKind.Null))
                foreach (var x in e.EnumerateArray()) {
                    var s = x.GetString();
                    Need(!string.IsNullOrWhiteSpace(s) && (!external || values.Count < 128));
                    values.Add(external ? Local(s!) : s!);
                }
            Need(external || values.Count != 0);
            result[field] = values.ToArray();
        }
        return (result,h);
    }

    static (string name,string manifest,string dll) Driver(string p, string? required)
    {
        Plain(p, true);
        var (m,h) = Read(Path.Combine(p,"driver.vrdrivermanifest"));
        var n = m.GetProperty("name").GetString()!;
        Need(Regex.IsMatch(n, @"^[A-Za-z0-9_.-]+\z") && (required == null || n == required));
        foreach (var q in m.EnumerateObject()) {
            if (CI.Equals(q.Name,"resourceOnly")) Need(!q.Value.GetBoolean());
            if (CI.Equals(q.Name,"directory")) Need(q.Name == "directory" && q.Value.GetString() == "");
        }
        if (required != null)
            Need(m.GetProperty("alwaysActivate").GetBoolean() && !m.GetProperty("resourceOnly").GetBoolean() && m.GetProperty("directory").GetString()=="");
        else Need(!Rx(n, "roy.*smooth|smooth.*roy"));
        var bin = Path.Combine(p,"bin","win64");
        var dll = Path.Combine(bin,$"driver_{n}.dll");
        Plain(dll, false);
        Need(new System.IO.FileInfo(dll).Length > 0);
        foreach(var k in new[]{Stable,Owner})
            // Windows checks both file and directory existence, like Test-Path.
            if (k != n) Need(!Exists(Path.Combine(bin,$"driver_{k}.dll")));
        return (n,h,Digest(dll));
    }
    static bool Exists(string path) {
        try { File.GetAttributes(path); return true; }
        catch(FileNotFoundException) { return false; }
        catch(DirectoryNotFoundException) { return false; }
    }

    static void Compare(string phase,string baseline,string current,string stable,string owner,string seal)
    {
        Need(new[]{"Before","Detached","OwnerOnly","Removed","Restored"}.Contains(phase));
        step="snapshot";
        baseline=Local(baseline); current=Local(current);
        Need(!CI.Equals(baseline,current));
        var (b,bh)=Snapshot(baseline); var (c,ch)=Snapshot(current);
        step="baseline";
        stable=Local(stable); owner=Local(owner);
        var initial=b["external_drivers"];
        Need(initial.Length>0 && CI.Equals(initial[^1],stable));
        step="driver-identity";
        var seen = new List<string>();
        var names = new HashSet<string>(CI);
        var pin = new List<string>{"roy-owner.3",bh};
        foreach (var p in initial.Append(owner)) {
            string dir=p+"\\";
            Need(!seen.Any(x=>x.StartsWith(dir,StringComparison.OrdinalIgnoreCase)||dir.StartsWith(x,StringComparison.OrdinalIgnoreCase)));
            seen.Add(dir);
            var (n,m,d)=Driver(p,CI.Equals(p,stable)?Stable:CI.Equals(p,owner)?Owner:null);
            Need(names.Add(n)); pin.AddRange([p,m,d]);
        }
        step="seal";
        var fingerprint=Hash(Utf8.GetBytes(string.Join('|',pin)));
        Need(phase=="Before" && seal.Length==0 || CI.Equals(seal,fingerprint));
        step="other-history";
        foreach(var f in Hist) Need(b[f].SequenceEqual(c[f],StringComparer.Ordinal));
        step="registration-list";
        var others=initial[..^1];
        var expected=phase switch {"Before" or "Restored"=>initial,"OwnerOnly"=>[..others,owner],_=>others};
        Need(expected.SequenceEqual(c["external_drivers"],StringComparer.Ordinal) && (phase!="Before"||bh==ch));
        Console.WriteLine(JsonSerializer.Serialize(new {ReadOnly=true,Match=true,Phase=phase,OtherDrivers=others.Length,Seal=fingerprint}));
    }

    static string Known(string id)
    {
        var g = new Guid(id);
        var hr = SHGetKnownFolderPath(ref g,0,IntPtr.Zero,out var ptr);
        try { Need(hr==0 && ptr != IntPtr.Zero); return Local(Marshal.PtrToStringUni(ptr)!); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }
    static void Context()
    {
        step="context-package";
        uint len=0;
        Need(GetCurrentPackageFullName(ref len,IntPtr.Zero)==15700);
        step="context-account";
        var shell=GetShellWindow();
        Need(shell!=IntPtr.Zero && GetWindowThreadProcessId(shell,out _)!=0);
        GetWindowThreadProcessId(shell,out uint pid);
        using var p=Process.GetProcessById((int)pid);
        using var me=Process.GetCurrentProcess();
        Need(p.SessionId==me.SessionId && CI.Equals(p.MainModule?.FileName,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")));
        if(!OpenProcessToken(p.Handle,8,out var tok)) throw new InvalidOperationException();
        using(tok)
        using(var explorer=new WindowsIdentity(tok.DangerousGetHandle()))
        using(var own=WindowsIdentity.GetCurrent())
            Need(own.User!=null && explorer.User!=null && own.User.Equals(explorer.User));
        step="context-folders";
        string profile=Known("5E6C858F-0E22-4760-9AFE-EA3317B67173");
        string roaming=Known("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");
        string local=Known("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
        Need(CI.Equals(roaming,Path.Combine(profile,"AppData","Roaming")) && CI.Equals(local,Path.Combine(profile,"AppData","Local")));
        foreach (var (path,env,leaf) in new[]{(roaming,"APPDATA","RoyFingerSmoother"),(local,"LOCALAPPDATA","RoyFingerSmootherOwner3"),(local,"LOCALAPPDATA","openvr")}) {
            Need(CI.Equals(path,Environment.GetEnvironmentVariable(env)));
            Plain(path,true);
            var target=Path.Combine(path,leaf);
            if (Exists(target)) Plain(target,true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo { public uint Attr; public System.Runtime.InteropServices.ComTypes.FILETIME Create,Access,Write; public uint Serial,SizeHi,SizeLow,Links,IndexHi,IndexLow; }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern SafeFileHandle CreateFileW(string p,uint access,uint share,IntPtr sa,uint disp,uint flags,IntPtr tpl);
    [DllImport("kernel32",EntryPoint="GetFileInformationByHandle",SetLastError=true)] static extern bool FileInfoByHandle(SafeFileHandle h,out HandleInfo i);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder b,uint size,uint flags);
    [DllImport("kernel32",ExactSpelling=true)] static extern int GetCurrentPackageFullName(ref uint len,IntPtr name);
    [DllImport("shell32",ExactSpelling=true)] static extern int SHGetKnownFolderPath(ref Guid id,uint flags,IntPtr token,out IntPtr path);
    [DllImport("user32")] static extern IntPtr GetShellWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("advapi32",SetLastError=true)] static extern bool OpenProcessToken(IntPtr proc,uint access,out SafeAccessTokenHandle token);
}
