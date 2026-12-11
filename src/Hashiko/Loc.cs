using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text.Json;

namespace Hashiko;

/// <summary>
/// UI languages supported by the companion. Auto resolves to the OS UI
/// language at startup (zh for Chinese systems, ja for Japanese systems,
/// en for everything else).
/// </summary>
public enum UiLanguage
{
    Auto,
    Zh,
    En,
    Ja
}

/// <summary>
/// Menu / device string localization. All user-visible strings live in the
/// embedded i18n/strings.json resource (zh / en / ja); code never hardcodes
/// a language. Keys fall back to English when a language table is missing an
/// entry, so adding a menu option requires adding the key, never touching the
/// menu code.
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new();
    private static UiLanguage _setting = UiLanguage.Auto;
    private static UiLanguage _effective = UiLanguage.En;

    /// <summary>OS UI language detected at startup (what "auto" resolves to).</summary>
    public static UiLanguage Detected { get; private set; } = UiLanguage.En;

    /// <summary>The language the user picked (Auto = follow the OS).</summary>
    public static UiLanguage Setting => _setting;

    /// <summary>The language currently in effect after resolving Auto.</summary>
    public static UiLanguage Effective => _effective;

    // Read the raw LANGID so "follow the system" reflects the Windows UI
    // language rather than whichever culture happens to be on this thread.
    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    static Loc()
    {
        LoadResources();
        Detected = DetectOs();
        _effective = Detected;
    }

    private static void LoadResources()
    {
        try
        {
            var asm = typeof(Loc).Assembly;
            using var stream = asm.GetManifestResourceStream("Hashiko.i18n.strings.json");
            if (stream == null) throw new InvalidOperationException("strings.json resource missing");
            using var reader = new StreamReader(stream);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                reader.ReadToEnd());
            if (parsed != null)
                foreach (var (lang, table) in parsed)
                    Tables[lang] = table;
        }
        catch (Exception ex)
        {
            Logger.Error($"loc: failed to load strings.json: {ex.Message}");
        }
    }

    private static UiLanguage DetectOs()
    {
        try
        {
            var lang = GetUserDefaultUILanguage();
            var primary = lang & 0x3FF;
            if (primary == 0x04) return UiLanguage.Zh; // zh-CN / zh-TW / zh-HK / zh-SG ...
            if (primary == 0x11) return UiLanguage.Ja; // ja-JP
        }
        catch
        {
            // keep the en default
        }
        return UiLanguage.En;
    }

    /// <summary>
    /// Merge a pack's i18n/strings.json over the built-in tables (SPEC §3.6:
    /// pack keys override the app defaults). Called on the UI thread when the
    /// active pack changes; missing languages keep the app tables.
    /// </summary>
    public static void MergePackStrings(Dictionary<string, Dictionary<string, string>>? pack)
    {
        // Pack overrides replace the previous identity, including when the next
        // pack supplies no overrides at all.
        Tables.Clear();
        LoadResources();
        if (pack == null) return;
        foreach (var (lang, table) in pack)
        {
            if (!Tables.TryGetValue(lang, out var current))
                Tables[lang] = current = new Dictionary<string, string>();
            foreach (var kv in table)
                if (!IsProductKey(kv.Key)) current[kv.Key] = kv.Value;
        }
    }

    /// <summary>
    /// Switch the UI language. "auto" (or anything unknown) follows the OS;
    /// the resolved language is applied immediately by every caller.
    /// </summary>
    public static void Initialize(string? langCode)
    {
        _setting = (langCode ?? "").Trim().ToLowerInvariant() switch
        {
            "zh" => UiLanguage.Zh,
            "en" => UiLanguage.En,
            "ja" => UiLanguage.Ja,
            _ => UiLanguage.Auto
        };
        _effective = _setting == UiLanguage.Auto ? Detected : _setting;
    }

    /// <summary>Settings code ("auto" / "zh" / "en" / "ja") for a language.</summary>
    public static string Code(UiLanguage lang) => lang switch
    {
        UiLanguage.Zh => "zh",
        UiLanguage.En => "en",
        UiLanguage.Ja => "ja",
        _ => "auto"
    };

    /// <summary>Native name of a language, identical in every language table.</summary>
    public static string LangName(UiLanguage lang) => lang switch
    {
        UiLanguage.Zh => T("lang.name.zh"),
        UiLanguage.Ja => T("lang.name.ja"),
        _ => T("lang.name.en")
    };
    /// <summary>
    /// Diagnostics: compare the zh/en/ja key sets. Returns 0 when all three
    /// tables carry exactly the same keys, 1 otherwise. This is what keeps
    /// "adding a menu option" from silently breaking one of the languages.
    /// </summary>
    public static int RunKeyAudit()
    {
        var langs = new[] { "zh", "en", "ja" };
        var allKeys = new HashSet<string>();
        foreach (var lang in langs)
            if (Tables.TryGetValue(lang, out var t))
                foreach (var k in t.Keys)
                    allKeys.Add(k);

        var missing = 0;
        foreach (var lang in langs)
        {
            if (!Tables.TryGetValue(lang, out var t))
            {
                Logger.Error($"lang-test: table '{lang}' missing");
                missing++;
                continue;
            }
            foreach (var k in allKeys)
                if (!t.ContainsKey(k))
                {
                    Logger.Error($"lang-test: '{lang}' missing key '{k}'");
                    missing++;
                }
            Logger.Info($"lang-test: '{lang}' has {t.Count} keys");
        }
        Logger.Info(missing == 0
            ? $"lang-test: OK (identical key sets, {allKeys.Count} keys)"
            : $"lang-test: {missing} missing entries");
        return missing == 0 ? 0 : 1;
    }

    /// <summary>
    /// Localized string for the current effective language, with format args.
    /// Falls back to English, then to the key itself, so a missing entry can
    /// never crash the menu.
    /// </summary>
    private static bool IsProductKey(string key) =>
        key.StartsWith("app.", StringComparison.Ordinal) ||
        key.StartsWith("mode.", StringComparison.Ordinal) ||
        key is "device.title" or "already.title" or "already.msg" or "balloon.ready";

    /// <summary>Localized resource group for a renderer, including English fallbacks.</summary>
    public static Dictionary<string, string> WithPrefix(string prefix) => Tables.Values
        .SelectMany(t => t.Keys).Distinct(StringComparer.Ordinal)
        .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
        .ToDictionary(k => k[prefix.Length..], k => T(k), StringComparer.Ordinal);

    public static string T(string key, params object[] args) =>
        ForLanguage(Code(_effective), key, args);

    /// <summary>Translate a fixed installation identity without changing the runtime UI.</summary>
    public static string ForLanguage(string language, string key, params object[] args)
    {
        var table = language is "zh" or "ja" ? language : "en";
        string? text = null;
        if (Tables.TryGetValue(table, out var t) && t.TryGetValue(key, out var found))
            text = found;
        if (text == null && table != "en" &&
            Tables.TryGetValue("en", out var en) && en.TryGetValue(key, out var enFound))
            text = enFound;
        if (text == null) text = key;
        try { return args.Length > 0 ? string.Format(text, args) : text; }
        catch { return text; }
    }
}
