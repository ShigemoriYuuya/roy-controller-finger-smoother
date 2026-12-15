using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoyAssist.Core;

internal static class Profiles
{
    public const string Version = "roy-frame_controller-R1-standard-v1";
    public const string Method = "alpha02-sent-v1";
    public static readonly string[] Keys = ["left|ring", "left|pinky", "right|ring", "right|pinky"];
    public static int Index(Hand h, Finger f) =>
        Enum.IsDefined(h) && Enum.IsDefined(f) ? (int)h * 2 + (int)f : throw new ArgumentOutOfRangeException();
    public static int First(int i) => (i & 1) == 0 ? 17 : 22;
    public static int Position(int i) => First(i) - 14;

    static double[] Vector(JsonNode v, int n, double tolerance)
    {
        var a = v.AsArray().Select(x => x!.GetValue<double>()).ToArray();
        if (a.Length != n || a.Any(x => !double.IsFinite(x)) ||
            Math.Abs(Math.Sqrt(a.Sum(x => x * x)) - 1) > tolerance) throw new InvalidDataException("Invalid unit vector");
        return a;
    }
    public static Joint Create(double[] o, double[] u, double c, double sigma)
    {
        if (!(c >= 5 && c < 150 && sigma > 0 && sigma <= 180)) throw new InvalidDataException("Invalid joint range");
        return new(o, u, c, sigma, c + Math.Min(c * .2, 10));
    }
    static Joint[] Read(int i, Func<string, string, JsonNode> get)
    {
        return Enumerable.Range(First(i), 3).Select(j =>
        {
            string key = j.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Create(Vector(get(key, "o"), 4, 1e-4), Vector(get(key, "u"), 3, 1e-5),
                get(key, "C").GetValue<double>(), get(key, "sigma").GetValue<double>());
        }).ToArray();
    }

    public static Joint[][] Standards()
    {
        using var stream = typeof(Profiles).Assembly.GetManifestResourceStream("RoyAssist.Standard.json")
            ?? throw new InvalidDataException("標準データがありません。");
        var obj = JsonNode.Parse(stream)!;
        if ((string?)obj["version"] != Version || (string?)obj["type"] != "frame_controller" ||
            (string?)obj["range"] != "R1 (WithoutController)" || (string?)obj["model"]!["left"] != "Roy_Left" ||
            (string?)obj["model"]!["right"] != "Roy_Right") throw new InvalidDataException("対応外の標準データです。");
        return Keys.Select((key, i) => Read(i, (j, k) => obj["fingers"]![key]!["joints"]![j]![k]!)).ToArray();
    }

    public static Joint[]? Personal(JsonNode? p, int i)
    {
        try
        {
            if (p is not JsonObject || (string?)p["method"] != Method || (string?)p["standard"] != Version ||
                (string?)p["model"] != (i < 2 ? "Roy_Left" : "Roy_Right") || (string?)p["type"] != "frame_controller" ||
                (string?)p["hand"] != Keys[i].Split('|')[0] || (string?)p["finger"] != Keys[i].Split('|')[1] ||
                (string?)p["range"] != "1") return null;
            foreach (string k in new[] { "o", "u", "C", "sigma" })
                if (p[k] is not JsonObject map || map.Count != 3) return null;
            return Read(i, (j, k) => p[k]![j] ?? throw new InvalidDataException());
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or
            JsonException or OverflowException or ArgumentException) { return null; }
    }

    public static JsonObject Encode(Joint[] profile, int i)
    {
        var result = new JsonObject
        {
            ["method"] = Method, ["standard"] = Version, ["model"] = i < 2 ? "Roy_Left" : "Roy_Right",
            ["type"] = "frame_controller", ["hand"] = Keys[i].Split('|')[0], ["finger"] = Keys[i].Split('|')[1], ["range"] = "1"
        };
        foreach (string k in new[] { "o", "u", "C", "sigma" }) result[k] = new JsonObject();
        for (int j = 0; j < 3; j++)
        {
            var p = profile[j];
            string key = (First(i) + j).ToString(System.Globalization.CultureInfo.InvariantCulture);
            result["o"]![key] = JsonSerializer.SerializeToNode(p.O);
            result["u"]![key] = JsonSerializer.SerializeToNode(p.U);
            result["C"]![key] = p.C;
            result["sigma"]![key] = p.Sigma;
        }
        return result;
    }
}

internal sealed class SettingsStore
{
    const int Limit = 65536;
    const string Schema = "roy-owner3-assist-v1";
    readonly string path;
    // null means genuinely missing. A sharing violation, malformed future schema or
    // changed-on-disk file must never be treated as permission to create defaults.
    byte[]? current;
    readonly JsonObject document = new();
    readonly JsonObject personal = new();
    public FingerSettings[] Controls { get; } = Enumerable.Range(0, 4).Select(_ => new FingerSettings()).ToArray();
    public Joint[]?[] SavedProfiles { get; } = new Joint[]?[4];
    string error = "";
    public string Error { get => Volatile.Read(ref error); private set => Volatile.Write(ref error, value); }
    public string Notice { get; private set; } = "";
    // No migration, backup, read or write access to an Assist path in observation mode.
    internal SettingsStore() { path = ""; }
    public SettingsStore(string settingsPath)
    {
        path = Path.GetFullPath(settingsPath);
        try
        {
            GuardPath(path);
            try { current = Read(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            JsonObject root;
            try { root = Parse(current); }
            catch (JsonException) { Backup(current); return; }
            if ((string?)root["schema"] != Schema)
            {
                Error = "未対応の設定形式です。元のファイルを変更せず、補正と保存を停止しました。";
                return;
            }
            bool clean = !root.ContainsKey("cleanExit") ? false : root["cleanExit"]!.GetValue<bool>();
            personal = root["personal"]?.DeepClone().AsObject() ?? new();
            for (int i = 0; i < 4; i++)
            {
                string key = Profiles.Keys[i];
                Controls[i] = LoadControl(root["fingers"]![key]!, (i & 1) == 1);
                SavedProfiles[i] = Profiles.Personal(personal[key], i);
            }
            document = root;
            if (!clean) Notice = "前回は正常終了しなかったため、全指のチェックを外しました。";
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            Error = "設定を読み込めません。原本を保護し、補正と保存を停止しました。";
            Array.Fill(Controls, new FingerSettings());
            Array.Clear(SavedProfiles);
        }
    }

    static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
        or InvalidOperationException or FormatException or JsonException or ArgumentException or NullReferenceException or OverflowException;
    static void GuardPath(string file)
    {
        for (string? p = file; p != null; p = Path.GetDirectoryName(p))
        {
            var part = Path.GetFileName(p).TrimEnd(' ', '.').ToLowerInvariant();
            if (part is "roycontrollerfix" or "roy-controller-finger-smoother" or "royfingersmoother"
                or "royfingersmootherownerpreview" or "royfingersmootherpreview")
                throw new InvalidDataException("製品の設定先は使用できません。");
            try
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("リンク先の設定は変更できません。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static JsonObject Parse(byte[] bytes)
    {
        // JsonNode materializes lazily. Walk all fields, including unknown extensions,
        // to reject duplicate keys and unpaired surrogates before allowing any edit.
        static void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                HashSet<string> seen = new(StringComparer.Ordinal);
                foreach (var p in e.EnumerateObject())
                {
                    if (!seen.Add(p.Name)) throw new InvalidDataException("設定のキーが重複しています。");
                    Walk(p.Value);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var v in e.EnumerateArray()) Walk(v);
            else if (e.ValueKind == JsonValueKind.String)
                _ = e.GetString();
        }
        using var doc = JsonDocument.Parse(bytes);
        Walk(doc.RootElement);
        return JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("設定形式が異なります。");
    }

    static void WriteAndVerify(string file, byte[] bytes)
    {
        using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            f.Write(bytes);
            f.Flush(true);
        }
        if (!bytes.AsSpan().SequenceEqual(Read(file))) throw new IOException("書込確認に失敗しました。");
    }

    void Backup(byte[] original)
    {
        string backup = Path.ChangeExtension(path,".bad");
        if (File.Exists(backup)) backup = Path.ChangeExtension(path, Guid.NewGuid().ToString("N") + ".bad");
        try
        {
            WriteAndVerify(backup, original);
            Notice = $"設定が壊れていたため {Path.GetFileName(backup)} に退避し、初期値で起動しました。";
        }
        catch (Exception e) when (Recoverable(e))
        {
            Error = "設定の退避を確認できません。原本を残し、補正と保存を停止しました。";
        }
    }

    static byte[] Read(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (f.Length > Limit) throw new InvalidDataException("設定がサイズ上限を超えています。");
        byte[] bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        return bytes;
    }
    static int Number(JsonNode? n, int max = 100, int min = 0)
    {
        if (n is JsonValue value && value.TryGetValue<int>(out int v) && v >= min && v <= max) return v;
        throw new InvalidDataException("設定値が範囲外です。");
    }
    static FingerSettings LoadControl(JsonNode f, bool pinky)
    {
        var b = f["base"]?.GetValue<string>();
        if (b is not ("personal" or "standard")) throw new InvalidDataException();
        // Owner.3: validate the field, but never arm even a cleanly closed session.
        _ = f["selected"]!.GetValue<bool>();
        return new(false, Number(f["deadZone"]), Number(f["level"], pinky ? 300 : 100),
            f["openOverride"] is null ? null : Number(f["openOverride"]), b,
            pinky && f["limitDeg"] != null ? Number(f["limitDeg"],45) : 10,
            pinky && f["sensitivity"] != null ? Number(f["sensitivity"],300,100) : 100);
    }
    // The session commits only after the writer finishes and the candidate is
    // still valid. Only committed replacements override the original JSON.
    readonly Joint[]?[] committed = new Joint[]?[4];
    public void Commit(int index, Joint[] profile)
    {
        committed[index] = SavedProfiles[index] = profile;
        Controls[index] = Controls[index] with { Base = "personal" };
    }

    public bool Save(bool clean, int replace = -1, Joint[]? profile = null)
    {
        var updates = new Joint[]?[4];
        if (replace != -1)
        {
            if (replace is < 0 or > 3 || profile == null)
            {
                Error = "個人値の形式が異なります。";
                return false;
            }
            updates[replace] = profile;
        }
        if (!Write(clean, Controls, updates)) return false;
        if (replace >= 0) Commit(replace, profile!);
        return true;
    }

    // Single writer. Never read or modify the session's live controls here.
    public bool Write(bool clean, FingerSettings[] controls, Joint[]?[] updates,
        Action? beforeSave = null, CancellationToken cancellation = default, bool stage = false)
    {
        if (path.Length == 0 || Error.Length != 0) return false;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool ownsTemp = false;
        try
        {
            beforeSave?.Invoke();
            if (cancellation.IsCancellationRequested) return true;
            GuardPath(path);
            var root = document.DeepClone().AsObject();
            root["schema"] = Schema;
            root["cleanExit"] = clean;
            var f = root["fingers"]?.AsObject() ?? new();
            var p = personal.DeepClone().AsObject();
            // The GUI has requested these manual measurements, but a hand may
            // disconnect during disk IO. Never reload an unconfirmed replacement.
            // The next serial write either promotes or discards the staged data.
            root.Remove("awaitingGeneration");
            var staged = new JsonObject();
            for (int i = 0; i < 4; i++)
            {
                var c = controls[i];
                if (committed[i] is { } previous) p[Profiles.Keys[i]] = Profiles.Encode(previous, i);
                if (updates[i] is { } profile)
                {
                    if (profile.Length != 3 || profile.Any(j => j.Target != j.C + Math.Min(.2 * j.C, 10)))
                        throw new InvalidDataException("個人値の形式が異なります。");
                    (stage ? staged : p)[Profiles.Keys[i]] = Profiles.Encode(profile, i);
                }
                var v = f[Profiles.Keys[i]]?.AsObject() ?? new();
                v["selected"] = false; v["deadZone"] = c.DeadZone; v["level"] = c.Level;
                if ((i & 1) == 1) { v["limitDeg"] = c.Limit; v["sensitivity"] = c.Sensitivity; }
                v["openOverride"] = c.OpenOverride; v["base"] = !stage && updates[i] != null ? "personal" : c.Base;
                if (v.Parent == null) f[Profiles.Keys[i]] = v;
            }
            if (f.Parent == null) root["fingers"] = f;
            root["personal"] = p;
            if (staged.Count != 0) root["awaitingGeneration"] = staged;
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(root,
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (bytes.Length > Limit) throw new InvalidDataException();
            var check = Parse(bytes);
            foreach (var key in Profiles.Keys) _ = LoadControl(check["fingers"]![key]!, key.EndsWith("|pinky", StringComparison.Ordinal));
            for (int i = 0; i < 4; i++)
                if (updates[i] != null && Profiles.Personal(check[stage ? "awaitingGeneration" : "personal"]![Profiles.Keys[i]], i) == null)
                    throw new InvalidDataException("個人値を確認できません。");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                file.Write(bytes);
                file.Flush(true);
            }
            if (!bytes.AsSpan().SequenceEqual(Read(temp))) throw new IOException("書込確認に失敗しました。");
            GuardPath(path);
            if (current == null)
            {
                if (cancellation.IsCancellationRequested) return true;
                File.Move(temp, path, false); // never replace a file that appeared after startup
            }
            else
            {
                // Deny in-place writers for the comparison and atomic replacement.
                using var live = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (live.Length != current.Length) throw new IOException("設定が外部で変更されました。");
                byte[] bytesOnDisk = new byte[current.Length];
                live.ReadExactly(bytesOnDisk);
                if (!current.AsSpan().SequenceEqual(bytesOnDisk)) throw new IOException("設定が外部で変更されました。");
                if (cancellation.IsCancellationRequested) return true;
                File.Replace(temp, path, null);
            }
            ownsTemp = false;
            current = bytes;
            return true;
        }
        catch (Exception e) when (Recoverable(e))
        {
            Error = "保存できません。前のファイルを残し、補正を停止しました。保存先を確認して再起動してください。";
            return false;
        }
        finally { try { if (ownsTemp) File.Delete(temp); } catch (Exception ex) when (Recoverable(ex)) { } }
    }
}
