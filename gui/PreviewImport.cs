#if ROY_OWNER_PREVIEW && !ROY_OWNER_DEMO_ONLY
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace FingerSmootherGui;

internal static class PreviewImport
{
    private static string L(string ja, string en) => Loc.Language == "ja" ? ja : en;
    private const string Title = "Roy Finger Smoother • Preview";

    internal static ConfigJsonModel Validate(string json)
    {
        var raw = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
        var model = JsonSerializer.Deserialize<ConfigJsonModel>(json) ?? throw new JsonException();
        if (model.SchemaVersion != ConfigStorage.CurrentSchemaVersion) throw new JsonException();
        model.Sanitize();
        if (!JsonNode.DeepEquals(raw, JsonSerializer.SerializeToNode(model))) throw new JsonException();
        return model;
    }

    internal static bool Exists(string path)
    {
        try {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static bool Copy(string? src, string dest, Func<ConfigJsonModel, MessageBoxResult> ask)
    {
        if (Exists(dest)) return true;
        using var file = src == null ? null : new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file is { Length: > 1048576 }) throw new InvalidDataException();
        var bytes = file == null ? JsonSerializer.SerializeToUtf8Bytes(ConfigStorage.CreateDefault()) : new byte[(int)file.Length];
        file?.ReadExactly(bytes);
        string Decode(byte[] data) => new System.Text.UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF');
        var choice = ask(Validate(Decode(bytes)));
        if (choice == MessageBoxResult.Cancel) return false;
        if (choice == MessageBoxResult.No) bytes = JsonSerializer.SerializeToUtf8Bytes(ConfigStorage.CreateDefault());
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
            try {
                output.Write(bytes);
                output.Flush(true);
                output.Position = 0;
                var check = new byte[bytes.Length];
                output.ReadExactly(check);
                if (!bytes.AsSpan().SequenceEqual(check)) throw new IOException();
                Validate(Decode(check));
            } catch { output.Dispose(); File.Delete(tmp); throw; }
        }
        try { File.Move(tmp, dest, false); }
        finally { File.Delete(tmp); }
        return true;
    }

    internal static bool Prepare(bool minimized)
    {
        try {
            var dest = ConfigStorage.ConfigPath;
            if (Exists(dest)) return true;
            if (minimized || Exists(ConfigStorage.BackupPath)) throw new IOException();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoyFingerSmoother");
            var src = Path.Combine(dir, "config.json");
            var bak = Path.Combine(dir, "config.bak.json");
            bool backup = !Exists(src);
            if (backup && !Exists(bak)) return Copy(null, dest, _ => MessageBoxResult.Yes);
            MessageBoxResult Ask(ConfigJsonModel m) => MessageBox.Show(
                (backup ? "config.bak.json\n" : "config.json\n") +
                $"Language: {m.Language}    Master: {m.MasterEnabled}    L/R link: {m.LinkLeftRight}    Presets: {m.Presets.Count}\n\n" +
                L("通常版の設定をコピーしますか？\nはい：別領域へコピー（通常版は変更しません）\nいいえ：初期設定で開始\nキャンセル：終了",
                  "Copy stable settings? Yes copies them independently, No starts fresh, Cancel exits."),
                Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
            try { return Copy(backup ? bak : src, dest, Ask); }
            catch (JsonException) when (!backup && Exists(bak)) {
                backup = true;
                return Copy(bak, dest, Ask);
            }
        } catch (Exception) {
            MessageBox.Show(L("設定を確認できないため起動を中止しました。設定ファイルとアクセス権を確認してください。",
                "Startup stopped. Check settings files and permissions."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }
}
#endif
