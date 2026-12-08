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
            Source = new Uri($"/RoyFingerSmoother;component/Resources/Strings.{lang}.xaml", UriKind.Relative)
        };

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
