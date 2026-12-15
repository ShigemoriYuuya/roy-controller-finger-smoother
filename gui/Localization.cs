// File: gui/Localization.cs
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;

namespace FingerSmootherGui;

/// <summary>
/// UI language switching (English / Japanese).
/// XAML binds with {DynamicResource S.*}, so swapping the merged dictionary updates the UI without a restart.
/// Code uses <see cref="Get"/> / <see cref="Format"/>, which read an immutable snapshot and are safe on worker threads.
/// </summary>
public static class Loc
{
    public const string Auto = "auto";
    public const string English = "en";
    public const string Japanese = "ja";

    private static volatile IReadOnlyDictionary<string, string> s_strings = new Dictionary<string, string>();
    private static ResourceDictionary? s_current;

    /// <summary>Resolved language actually in use ("en" or "ja")</summary>
    public static string Language { get; private set; } = English;

    public static event Action? LanguageChanged;

    public static bool IsValidSetting(string? setting) =>
        setting is Auto or English or Japanese;

    /// <summary>"auto" follows the Windows display language: Japanese if it is Japanese, otherwise English.</summary>
    public static string Resolve(string? setting) => setting switch
    {
        English => English,
        Japanese => Japanese,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? Japanese : English
    };

    /// <summary>Must be called on the UI thread.</summary>
    public static void Apply(string? setting)
    {
        string lang = Resolve(setting);
        var dict = new ResourceDictionary
        {
            Source = new Uri($"/{typeof(Loc).Assembly.GetName().Name};component/Resources/Strings.{lang}.xaml", UriKind.Relative)
        };

#if ROY_OWNER_PREVIEW
        bool ja = lang == Japanese;
        dict["S.Protected.Banner"] = ja ? "設定を読めないため平滑化設定の編集・送信・保存を停止中です。config.json を復旧して再読み込みしてください。" :
            "Cannot read config.json. Smoothing settings are locked, not sent or saved. Restore the file and reload.";
        dict["S.Msg.CorruptBackedUp"] = ja ? "破損した設定を {0} に退避しました。config.json を復旧するまで設定を送信・保存しません。\n{1}" :
            "Damaged settings were copied to {0}. Nothing will be sent or saved until config.json is restored.\n{1}";
        dict["S.Header.Subtitle"] = ja ? "Owner.3   /   追加補正は専用画面で毎回選択" :
            "Owner.3   /   Select B2 fingers in Roy Assist each launch";
        dict["S.Footer.Note"] = ja ? "「×」で記録を確定して終了します。強制終了時は未確定になる場合があります。" :
            "Close [X] to finish recording and quit. A forced exit can leave an incomplete log.";
        dict["S.Status.Active"] = ja ? "平滑化ドライバー・入力あり ({0})" : "Smoothing driver: input ({0})";
        dict["S.Status.Waiting"] = ja ? "平滑化ドライバー・入力待ち ({0})" : "Smoothing driver: waiting ({0})";
        dict["S.Status.Disconnected"] = ja ? "平滑化ドライバー・未接続" : "Smoothing driver: offline";
#endif
        var merged = Application.Current.Resources.MergedDictionaries;
        if (s_current != null)
        {
            merged.Remove(s_current);
        }
        merged.Add(dict);
        s_current = dict;

        var map = new Dictionary<string, string>();
        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                map[key] = value;
            }
        }
        s_strings = map;

        bool changed = Language != lang;
        Language = lang;
        if (changed)
        {
            LanguageChanged?.Invoke();
        }
    }

    public static string Get(string key) =>
        s_strings.TryGetValue(key, out string? value) ? value : key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
