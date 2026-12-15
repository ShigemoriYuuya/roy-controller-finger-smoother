// File: gui/ConfigStorage.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace FingerSmootherGui;

public class FingerJsonModel
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("minCutoff")] public float MinCutoff { get; set; } = 2.2f;
    [JsonPropertyName("beta")] public float Beta { get; set; } = 1.2f;
    [JsonPropertyName("dCutoff")] public float DCutoff { get; set; } = 1.0f;
    [JsonPropertyName("deadzoneDeg")] public float DeadzoneDeg { get; set; } = 0.8f;

    public FingerJsonModel Clone() => new()
    {
        Enabled = Enabled,
        MinCutoff = MinCutoff,
        Beta = Beta,
        DCutoff = DCutoff,
        DeadzoneDeg = DeadzoneDeg
    };

    public void Sanitize()
    {
        // ドライバー側 (ParseFingerJson) と同じ許容範囲。
        // GUIスライダーの範囲より広く、JSON手動編集による実験値を潰さない。
        MinCutoff = float.IsFinite(MinCutoff) ? Math.Clamp(MinCutoff, 0.1f, 30.0f) : 2.2f;
        Beta = float.IsFinite(Beta) ? Math.Clamp(Beta, 0.0f, 20.0f) : 1.2f;
        DCutoff = float.IsFinite(DCutoff) ? Math.Clamp(DCutoff, 0.1f, 20.0f) : 1.0f;
        DeadzoneDeg = float.IsFinite(DeadzoneDeg) ? Math.Clamp(DeadzoneDeg, 0.0f, 15.0f) : 0.8f;
    }

    public FingerParamBlock ToStruct() => new()
    {
        Enabled = Enabled ? 1u : 0u,
        MinCutoff = MinCutoff,
        Beta = Beta,
        DCutoff = DCutoff,
        DeadzoneDeg = DeadzoneDeg
    };
}

public class HandJsonModel
{
    [JsonPropertyName("thumb")] public FingerJsonModel Thumb { get; set; } = new() { MinCutoff = 5.0f, Beta = 1.5f, DeadzoneDeg = 0.3f };
    [JsonPropertyName("index")] public FingerJsonModel Index { get; set; } = new() { MinCutoff = 2.2f, Beta = 1.2f, DeadzoneDeg = 0.8f };
    [JsonPropertyName("middle")] public FingerJsonModel Middle { get; set; } = new() { MinCutoff = 2.2f, Beta = 1.2f, DeadzoneDeg = 0.8f };
    [JsonPropertyName("ring")] public FingerJsonModel Ring { get; set; } = new() { MinCutoff = 3.0f, Beta = 1.2f, DeadzoneDeg = 0.5f };
    [JsonPropertyName("pinky")] public FingerJsonModel Pinky { get; set; } = new() { MinCutoff = 3.0f, Beta = 1.2f, DeadzoneDeg = 0.5f };
    [JsonPropertyName("aux")] public FingerJsonModel Aux { get; set; } = new() { MinCutoff = 2.5f, Beta = 1.2f, DeadzoneDeg = 0.5f };

    public HandJsonModel Clone() => new()
    {
        Thumb = Thumb.Clone(),
        Index = Index.Clone(),
        Middle = Middle.Clone(),
        Ring = Ring.Clone(),
        Pinky = Pinky.Clone(),
        Aux = Aux.Clone()
    };

    public void Sanitize()
    {
        Thumb ??= new FingerJsonModel { MinCutoff = 5.0f, Beta = 1.5f, DeadzoneDeg = 0.3f };
        Index ??= new FingerJsonModel { MinCutoff = 2.2f, Beta = 1.2f, DeadzoneDeg = 0.8f };
        Middle ??= new FingerJsonModel { MinCutoff = 2.2f, Beta = 1.2f, DeadzoneDeg = 0.8f };
        Ring ??= new FingerJsonModel { MinCutoff = 3.0f, Beta = 1.2f, DeadzoneDeg = 0.5f };
        Pinky ??= new FingerJsonModel { MinCutoff = 3.0f, Beta = 1.2f, DeadzoneDeg = 0.5f };
        Aux ??= new FingerJsonModel { MinCutoff = 2.5f, Beta = 1.2f, DeadzoneDeg = 0.5f };

        Thumb.Sanitize();
        Index.Sanitize();
        Middle.Sanitize();
        Ring.Sanitize();
        Pinky.Sanitize();
        Aux.Sanitize();
    }

    public HandConfigBlock ToStruct() => new()
    {
        Thumb = Thumb.ToStruct(),
        Index = Index.ToStruct(),
        Middle = Middle.ToStruct(),
        Ring = Ring.ToStruct(),
        Pinky = Pinky.ToStruct(),
        Aux = Aux.ToStruct()
    };
}

/// <summary>
/// ユーザープリセット（両手の全指・全パラメーターと左右連動）。masterEnabled は含めない。
/// </summary>
public class UserPresetModel
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("linkLeftRight")] public bool LinkLeftRight { get; set; } = true;
    [JsonPropertyName("left")] public HandJsonModel Left { get; set; } = new();
    [JsonPropertyName("right")] public HandJsonModel Right { get; set; } = new();

    public UserPresetModel Clone() => new()
    {
        Name = Name,
        LinkLeftRight = LinkLeftRight,
        Left = Left.Clone(),
        Right = Right.Clone()
    };

    public void Sanitize()
    {
        Name = (Name ?? "").Trim();
        Left ??= new HandJsonModel();
        Right ??= new HandJsonModel();
        Left.Sanitize();
        Right.Sanitize();
        if (LinkLeftRight)
        {
            Right = Left.Clone();
        }
    }

    /// <summary>現在の設定からプリセットを作る。左右連動中は右手を左手と完全に揃えて保存する。</summary>
    public static UserPresetModel FromConfig(string name, ConfigJsonModel config) => new()
    {
        Name = name,
        LinkLeftRight = config.LinkLeftRight,
        Left = config.Left.Clone(),
        Right = config.LinkLeftRight ? config.Left.Clone() : config.Right.Clone()
    };

    /// <summary>プリセットの値を設定へ展開する（masterEnabled は変えない）</summary>
    public void ApplyTo(ConfigJsonModel config)
    {
        config.LinkLeftRight = LinkLeftRight;
        config.Left = Left.Clone();
        config.Right = LinkLeftRight ? Left.Clone() : Right.Clone();
    }

    /// <summary>
    /// 現在の設定がこのプリセットと一致するか。左右連動中は左手だけ、非連動時は両手を比べる。
    /// Aux はスライダーを表示していないため enabled だけを比べる。
    /// </summary>
    public bool Matches(ConfigJsonModel config)
    {
        if (config.LinkLeftRight != LinkLeftRight) return false;
        if (!HandMatches(Left, config.Left)) return false;
        return LinkLeftRight || HandMatches(Right, config.Right);
    }

    private static bool HandMatches(HandJsonModel a, HandJsonModel b) =>
        FingerMatches(a.Thumb, b.Thumb) &&
        FingerMatches(a.Index, b.Index) &&
        FingerMatches(a.Middle, b.Middle) &&
        FingerMatches(a.Ring, b.Ring) &&
        FingerMatches(a.Pinky, b.Pinky) &&
        a.Aux.Enabled == b.Aux.Enabled;

    private static bool FingerMatches(FingerJsonModel a, FingerJsonModel b)
    {
        const float eps = 1e-4f;
        return a.Enabled == b.Enabled &&
               Math.Abs(a.MinCutoff - b.MinCutoff) <= eps &&
               Math.Abs(a.Beta - b.Beta) <= eps &&
               Math.Abs(a.DCutoff - b.DCutoff) <= eps &&
               Math.Abs(a.DeadzoneDeg - b.DeadzoneDeg) <= eps;
    }
}

public class ConfigJsonModel
{
    /// <summary>v1（プリセット機能なし）のファイルは 0 として読み込まれる。保存時は常に CurrentSchemaVersion。</summary>
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 0;
    [JsonPropertyName("masterEnabled")] public bool MasterEnabled { get; set; } = true;
    [JsonPropertyName("linkLeftRight")] public bool LinkLeftRight { get; set; } = true;
    /// <summary>最後に適用・保存したプリセット（"builtin:strong" / "user:名前"）。どれでもなければ空文字。</summary>
    [JsonPropertyName("activePresetId")] public string ActivePresetId { get; set; } = "";
    [JsonPropertyName("left")] public HandJsonModel Left { get; set; } = new();
    [JsonPropertyName("right")] public HandJsonModel Right { get; set; } = new();
    [JsonPropertyName("presets")] public List<UserPresetModel> Presets { get; set; } = new();
    /// <summary>UI language: "auto" (follow Windows) / "en" / "ja". The driver ignores this key.</summary>
    [JsonPropertyName("language")] public string Language { get; set; } = Loc.Auto;

    public void Sanitize()
    {
        Left ??= new HandJsonModel();
        Right ??= new HandJsonModel();
        Left.Sanitize();
        Right.Sanitize();
        ActivePresetId ??= "";
        if (!Loc.IsValidSetting(Language)) Language = Loc.Auto;

        // 不正な名前・重複名（大文字小文字を区別しない）を除き、件数を上限で切り詰める
        var cleaned = new List<UserPresetModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in Presets ?? new List<UserPresetModel>())
        {
            if (preset == null) continue;
            preset.Sanitize();
            if (PresetCatalog.ValidateName(preset.Name) != null) continue;
            if (!seen.Add(preset.Name)) continue;
            cleaned.Add(preset);
            if (cleaned.Count >= PresetCatalog.MaxUserPresets) break;
        }
        Presets = cleaned;

        if (PresetCatalog.Resolve(this, ActivePresetId) == null)
        {
            ActivePresetId = "";
        }
    }

    public UserPresetModel? FindUserPreset(string name) =>
        Presets.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public SharedConfigPayload ToPayload(uint revision) => new()
    {
        Magic = SharedConfigConstants.Magic,
        MasterEnabled = MasterEnabled ? 1u : 0u,
        LinkLeftRight = LinkLeftRight ? 1u : 0u,
        ConfigRevision = revision,
        Left = Left.ToStruct(),
        Right = Right.ToStruct()
    };
}

/// <summary>組み込みプリセット（[標準] 強め / 弱め）と、プリセット ID・名前の規則</summary>
public static class PresetCatalog
{
    public const string StrongId = "builtin:strong";
    public const string WeakId = "builtin:weak";
    public const string UserIdPrefix = "user:";
    /// <summary>Prefixes reserved for built-in presets in every UI language, so switching language never collides.</summary>
    public static readonly string[] ReservedPrefixes = { "[標準]", "[Built-in]" };
    public const int MaxUserPresets = 32;
    public const int MaxNameLength = 32;

    /// <summary>新規作成・初期値へリセット・設定ファイル破損時の既定値</summary>
    public const string DefaultId = StrongId;

    /// <summary>Built-in preset IDs. Only the ID is stored in config.json; the name is shown in the current UI language.</summary>
    public static readonly IReadOnlyList<string> BuiltinIds = new[] { StrongId, WeakId };

    public static string BuiltinDisplayName(string id) => id switch
    {
        StrongId => Loc.Get("S.Preset.Strong"),
        WeakId => Loc.Get("S.Preset.Weak"),
        _ => id
    };

    public static string UserId(string name) => UserIdPrefix + name;

    public static bool IsUserId(string? id) =>
        id != null && id.StartsWith(UserIdPrefix, StringComparison.Ordinal);

    public static string? UserNameFromId(string? id) =>
        IsUserId(id) ? id![UserIdPrefix.Length..] : null;

    /// <summary>組み込みプリセットを生成する（全指・dCutoff を含み、左右連動）</summary>
    public static UserPresetModel? CreateBuiltin(string id)
    {
        HandJsonModel hand;
        switch (id)
        {
            case StrongId:
                hand = MakeHand(
                    index: (0.5f, 0.3f, 0.8f, 0.6f),
                    middle: (0.5f, 0.3f, 0.8f, 0.8f),
                    thumb: (1.2f, 0.5f, 1.0f, 0.3f),
                    ringPinky: (2.0f, 0.8f, 1.0f, 0.5f));
                break;
            case WeakId:
                hand = MakeHand(
                    index: (2.0f, 1.2f, 1.0f, 0.5f),
                    middle: (2.0f, 1.2f, 1.0f, 0.5f),
                    thumb: (3.5f, 1.5f, 1.0f, 0.3f),
                    ringPinky: (3.0f, 1.2f, 1.0f, 0.5f));
                break;
            default:
                return null;
        }

        return new UserPresetModel { Name = BuiltinDisplayName(id), LinkLeftRight = true, Left = hand, Right = hand.Clone() };
    }

    /// <summary>ID から組み込み / ユーザープリセットを引く。見つからなければ null。</summary>
    public static UserPresetModel? Resolve(ConfigJsonModel config, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (IsUserId(id))
        {
            string name = UserNameFromId(id)!;
            return config.FindUserPreset(name);
        }
        return CreateBuiltin(id);
    }

    /// <summary>名前の検証。問題がなければ null、あればユーザー向けのエラー文を返す。</summary>
    public static string? ValidateName(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return Loc.Get("S.Name.Empty");
        if (name.Length > MaxNameLength) return Loc.Format("S.Name.TooLong", MaxNameLength);
        foreach (char c in name)
        {
            if (char.IsControl(c)) return Loc.Get("S.Name.Control");
        }
        foreach (string prefix in ReservedPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return Loc.Format("S.Name.Reserved", prefix);
            }
        }
        return null;
    }

    /// <summary>"My Preset N" / "マイプリセット N" (current UI language) with the smallest unused N</summary>
    public static string NextDefaultName(ConfigJsonModel config)
    {
        for (int n = 1; ; n++)
        {
            string candidate = Loc.Format("S.Preset.DefaultName", n.ToString(CultureInfo.InvariantCulture));
            if (config.FindUserPreset(candidate) == null) return candidate;
        }
    }

    /// <summary>複製用の名前 "{元名} (N)"。32文字を超える場合は元名の末尾を切り詰める。</summary>
    public static string DuplicateName(ConfigJsonModel config, string baseName)
    {
        for (int n = 2; ; n++)
        {
            string suffix = " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            string head = baseName.Length + suffix.Length > MaxNameLength
                ? baseName[..Math.Max(1, MaxNameLength - suffix.Length)]
                : baseName;
            string candidate = head + suffix;
            if (config.FindUserPreset(candidate) == null) return candidate;
        }
    }

    private static HandJsonModel MakeHand(
        (float mc, float b, float dc, float dz) index,
        (float mc, float b, float dc, float dz) middle,
        (float mc, float b, float dc, float dz) thumb,
        (float mc, float b, float dc, float dz) ringPinky)
    {
        static FingerJsonModel F((float mc, float b, float dc, float dz) v) => new()
        {
            Enabled = true, MinCutoff = v.mc, Beta = v.b, DCutoff = v.dc, DeadzoneDeg = v.dz
        };
        return new HandJsonModel
        {
            Index = F(index),
            Middle = F(middle),
            Thumb = F(thumb),
            Ring = F(ringPinky),
            Pinky = F(ringPinky),
            Aux = F((2.5f, 1.2f, 1.0f, 0.5f))
        };
    }
}

/// <summary>How <see cref="ConfigStorage.Load"/> ended.</summary>
public enum ConfigLoadStatus
{
    /// <summary>config.json was read and parsed.</summary>
    Loaded,
    /// <summary>There is no config.json yet (first start). Defaults are used and may be saved.</summary>
    NotFound,
    /// <summary>config.json was broken and has been copied to <see cref="ConfigLoadResult.BackupFileName"/>. Defaults are used.</summary>
    Corrupt,
    /// <summary>
    /// config.json exists (or might exist) but could not be read. Defaults are shown, but the file
    /// must not be overwritten, or the saved presets in it would be lost (protected mode).
    /// </summary>
    Unreadable
}

public sealed record ConfigLoadResult(ConfigLoadStatus Status, ConfigJsonModel Model, string? BackupFileName, string? Error);

public static class ConfigStorage
{
    public const int CurrentSchemaVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>Waits between read attempts while another process holds config.json (about 1 s in total).</summary>
    private static readonly int[] ReadRetryDelaysMs = { 50, 100, 200, 300, 400 };

    /// <summary>A JSON error can be an editor that is saving the file at this moment, so it is retried a little before it counts as broken.</summary>
    private static readonly int[] ParseRetryDelaysMs = { 100, 100 };

    private const long MaxLogBytes = 64 * 1024;
    private static readonly object LogLock = new();

    /// <summary>
    /// While true, <see cref="TrySave"/> never writes config.json. Set when the file could not be read,
    /// so that no code path can replace the user's file with defaults.
    /// </summary>
    public static bool WritesBlocked { get; set; }

    private static bool s_sessionBackupDone;

    public static string ConfigDirectory =>
#if ROY_PREVIEW
        PreviewOptions.Settings;
#else
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoyFingerSmoother");
#endif

    public static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public static string BackupPath => Path.Combine(ConfigDirectory, "config.bak.json");

    public static string LogPath => Path.Combine(ConfigDirectory, "gui.log");

    /// <summary>
    /// Reads config.json. File.Exists is not used on purpose: it also returns false when the file exists
    /// but cannot be accessed for a moment, which would look like a first start.
    /// </summary>
    /// <param name="retry">false = a single attempt (used for the quiet background re-check in protected mode).</param>
    public static ConfigLoadResult Load(bool retry = true)
    {
        int readFailures = 0;
        int parseFailures = 0;
        while (true)
        {
            string json;
            try
            {
#if ROY_OWNER_PREVIEW
                // An editor may replace the file between protected-mode retries.
                if (!PreviewOptions.SafeDirectory() || !PreviewOptions.SafeFiles())
                    throw new IOException("Unsafe owner settings path.");
#endif
                // FileShare.ReadWrite | Delete: still readable while a scanner or backup tool holds a write handle.
                using var stream = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                json = reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
#if ROY_OWNER_PREVIEW
                if (!PreviewOptions.Isolated || readFailures != 0 || parseFailures != 0 || WritesBlocked)
                    return new ConfigLoadResult(ConfigLoadStatus.Unreadable, CreateDefault(), null, MaskPaths(ex.Message));
#endif
                return new ConfigLoadResult(ConfigLoadStatus.NotFound, CreateDefault(), null, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (retry && readFailures < ReadRetryDelaysMs.Length)
                {
                    Log($"Load: read failed (attempt {readFailures + 1}), retrying. {Describe(ex)}");
                    Thread.Sleep(ReadRetryDelaysMs[readFailures++]);
                    continue;
                }
                // The quiet background re-check (retry == false) runs every few seconds; only the real start-up load is logged.
                if (retry) Log($"Load: config.json is unreadable, protected mode. {Describe(ex)}");
                return new ConfigLoadResult(ConfigLoadStatus.Unreadable, CreateDefault(), null, MaskPaths(ex.Message));
            }

            ConfigJsonModel? model = null;
            string? parseError = null;
            try
            {
#if ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY
                if (!PreviewOptions.Isolated) model = PreviewImport.Validate(json);
                else
#endif
                    model = JsonSerializer.Deserialize<ConfigJsonModel>(json, JsonOptions);
                if (model == null) parseError = "The file contains null.";
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                parseError = MaskPaths(ex.Message);
            }

            if (model == null)
            {
                if (!retry)
                {
                    // Quiet background re-check: an editor may be saving the file right now. Neither copy nor log;
                    // stay protected and look again in a few seconds (a user-started Retry does the full handling).
                    return new ConfigLoadResult(ConfigLoadStatus.Unreadable, CreateDefault(), null, parseError);
                }
                if (parseFailures < ParseRetryDelaysMs.Length)
                {
                    Log($"Load: parse failed (attempt {parseFailures + 1}), retrying. {parseError}");
                    Thread.Sleep(ParseRetryDelaysMs[parseFailures++]);
                    continue;
                }

                // Only continue with defaults once the broken file is safely copied away.
                // If the copy fails, protect the original instead of overwriting it later.
                if (TryBackupCorruptFile(out string? backupName, out string? backupError))
                {
                    Log($"Load: config.json is broken, copied to {backupName}. {parseError}");
                    // The broken file is kept as config.corrupt_*.json; do not let the first save copy it over a good config.bak.json.
                    s_sessionBackupDone = true;
                    return new ConfigLoadResult(ConfigLoadStatus.Corrupt, CreateDefault(), backupName, parseError);
                }
                Log($"Load: config.json is broken and could not be copied, protected mode. {parseError} / {backupError}");
                return new ConfigLoadResult(ConfigLoadStatus.Unreadable, CreateDefault(), null, parseError);
            }

            model.Sanitize();

            if (model.SchemaVersion < CurrentSchemaVersion)
            {
                MigrateFromV1(model);
                model.SchemaVersion = CurrentSchemaVersion;
                TrySave(model, out _);
            }
            return new ConfigLoadResult(ConfigLoadStatus.Loaded, model, null, null);
        }
    }

    /// <summary>
    /// v1 → v2 の移行。現在の left / right / linkLeftRight / masterEnabled は一切変えない。
    /// 組み込みプリセットのどれとも一致しない（ユーザーが調整した）場合は「従来の設定」として保存し選択状態にする。
    /// </summary>
    private static void MigrateFromV1(ConfigJsonModel model)
    {
        foreach (string builtinId in PresetCatalog.BuiltinIds)
        {
            if (PresetCatalog.CreateBuiltin(builtinId)!.Matches(model))
            {
                model.ActivePresetId = builtinId;
                return;
            }
        }

        // Stored user data from here on: the name is generated in the current UI language and never renamed later.
        string legacyName = Loc.Get("S.Preset.LegacyName");
        string name = legacyName;
        if (model.FindUserPreset(name) != null)
        {
            name = PresetCatalog.DuplicateName(model, legacyName);
        }
        model.Presets.Insert(0, UserPresetModel.FromConfig(name, model));
        if (model.Presets.Count > PresetCatalog.MaxUserPresets)
        {
            model.Presets.RemoveRange(PresetCatalog.MaxUserPresets, model.Presets.Count - PresetCatalog.MaxUserPresets);
        }
        model.ActivePresetId = PresetCatalog.UserId(name);
    }

    private static bool TryBackupCorruptFile(out string? backupName, out string? error)
    {
        backupName = null;
        error = null;
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string name = $"config.corrupt_{stamp}.json";
            File.Copy(ConfigPath, Path.Combine(ConfigDirectory, name), overwrite: false);
            backupName = name;
            return true;
        }
        catch (Exception ex)
        {
            error = Describe(ex);
            return false;
        }
    }

    /// <summary>新規・リセット・破損時の既定値（[標準] 強め、全体スイッチ ON）</summary>
    public static ConfigJsonModel CreateDefault()
    {
        var model = new ConfigJsonModel { SchemaVersion = CurrentSchemaVersion, MasterEnabled = true };
        PresetCatalog.CreateBuiltin(PresetCatalog.DefaultId)!.ApplyTo(model);
        model.ActivePresetId = PresetCatalog.DefaultId;
        return model;
    }

    /// <summary>
    /// アトミック置換で保存する。Defender のスキャン等で一時的にロックされることがあるため短くリトライし、
    /// それでも失敗した場合は例外を投げずに false を返す（共有メモリへの反映には影響しない）。
    /// File.Replace is not used: if its second rename fails, config.json is left missing.
    /// </summary>
    public static bool TrySave(ConfigJsonModel model, out string? error)
    {
        error = null;
        if (WritesBlocked)
        {
            error = Loc.Get("S.Protected.Banner");
            return false;
        }

        model.SchemaVersion = CurrentSchemaVersion;
#if ROY_OWNER_PREVIEW
        string tmpPath = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        const FileMode createMode = FileMode.CreateNew;
#else
        string tmpPath = ConfigPath + ".tmp";
        const FileMode createMode = FileMode.Create;
#endif
        const int maxAttempts = 5;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
#if ROY_OWNER_PREVIEW
                if (!PreviewOptions.SafeDirectory() || !PreviewOptions.SafeFiles())
                    throw new IOException("Unsafe owner settings path.");
#endif
                BackupOncePerSession();
                string json = JsonSerializer.Serialize(model, JsonOptions);
                using (var stream = new FileStream(tmpPath, createMode, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    // Make sure the data is on disk before the rename, so a power loss cannot leave a zero-filled file.
                    stream.Flush(flushToDisk: true);
                }
                File.Move(tmpPath, ConfigPath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                if (attempt < maxAttempts)
                {
                    Thread.Sleep(40 * attempt);
                }
                else
                {
                    Log($"Save: failed after {maxAttempts} attempts. {Describe(ex)}");
                }
            }
        }

        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        return false;
    }

    /// <summary>
    /// Before the first save of this run, keeps the previous config.json as config.bak.json (best effort).
    /// Only once per run, so the backup still holds the state from before this session.
    /// </summary>
    private static void BackupOncePerSession()
    {
        if (s_sessionBackupDone) return;
        try
        {
            File.Copy(ConfigPath, BackupPath, overwrite: true);
            s_sessionBackupDone = true;
        }
        catch (FileNotFoundException)
        {
            s_sessionBackupDone = true;  // nothing to keep yet (first start)
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Save: could not write config.bak.json. {Describe(ex)}");  // try again on the next save
        }
    }

    // -------------------------------------------------------------------------
    // Log (only problems are written; the user name in paths is masked)
    // -------------------------------------------------------------------------

    private static string Describe(Exception ex) =>
        $"{ex.GetType().Name} 0x{ex.HResult:X8}: {MaskPaths(ex.Message)}";

    /// <summary>Replaces the user's folders with placeholders, so a log pasted into an issue does not show the user name.</summary>
    public static string MaskPaths(string text)
    {
        static string Swap(string s, Environment.SpecialFolder folder, string token)
        {
            string path = Environment.GetFolderPath(folder);
            return string.IsNullOrEmpty(path) ? s : s.Replace(path, token, StringComparison.OrdinalIgnoreCase);
        }

        text = Swap(text, Environment.SpecialFolder.ApplicationData, "%APPDATA%");
        text = Swap(text, Environment.SpecialFolder.LocalApplicationData, "%LOCALAPPDATA%");
        text = Swap(text, Environment.SpecialFolder.UserProfile, "%USERPROFILE%");
        // The user name alone only as a whole path segment, so ordinary words (and the tokens above) are never touched.
        string user = Environment.UserName;
        if (!string.IsNullOrEmpty(user))
        {
            text = text.Replace($"\\{user}\\", "\\%USERNAME%\\", StringComparison.OrdinalIgnoreCase)
                       .Replace($"/{user}/", "/%USERNAME%/", StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    public static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(ConfigDirectory);
#if ROY_OWNER_PREVIEW
                if (!PreviewOptions.SafeDirectory() || !PreviewOptions.SafeFiles()) return;
#endif
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > MaxLogBytes)
                {
                    File.Move(LogPath, LogPath + ".old", overwrite: true);
                }
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                              + " " + MaskPaths(message) + Environment.NewLine;
                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
            // Logging must never break the app.
        }
    }
}
