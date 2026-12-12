using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FlashMeasure.Core.Localization;

public sealed record LocaleFragment(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("target")] string Target);

public sealed class LocalePack
{
    [JsonPropertyName("code")] public string Code { get; set; } = "zh-CN";
    [JsonPropertyName("displayName")] public string DisplayName { get; set; } = "简体中文 (ZH)";
    [JsonPropertyName("shortBadge")] public string ShortBadge { get; set; } = "中文";
    [JsonPropertyName("isDefault")] public bool IsDefault { get; set; }
    [JsonPropertyName("strings")] public Dictionary<string, string> Strings { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("uiMap")] public Dictionary<string, string> UiMap { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("fragments")] public List<LocaleFragment> Fragments { get; set; } = [];
}

public sealed record LocaleValidationIssue(string LocaleCode, string Category, string Key, string Detail);

public sealed record LocaleValidationReport(
    string DirectoryPath,
    IReadOnlyList<string> LoadedLocales,
    int BaseStringKeyCount,
    IReadOnlyList<LocaleValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Commercial external-JSON localization manager shared across FlashMeasure.Core and FlashMeasure.App.
/// Loads all locales/*.json packs at startup (zero-code multi-language expansion &amp; OEM terminology customization)
/// and provides semantic key lookup, safe {0}/{1} formatting, verdict formatting, and CI parity validation.
/// </summary>
public static partial class LocalizationManager
{
    public const string DefaultLanguageCode = "zh-CN";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    private static readonly object Sync = new();
    private static Dictionary<string, LocalePack> _packs = new(StringComparer.OrdinalIgnoreCase);
    private static string _currentLanguage = DefaultLanguageCode;
    private static string _loadedDirectory = "";

    public static event Action? LanguageChanged;

    static LocalizationManager()
    {
        ReloadFromDirectory(ResolveDefaultLocaleDirectory());
    }

    public static string LoadedDirectory => _loadedDirectory;

    public static IReadOnlyList<LocalePack> AvailableLanguages
    {
        get
        {
            lock (Sync)
            {
                return _packs.Values
                    .OrderByDescending(p => p.IsDefault)
                    .ThenBy(p => string.Equals(p.Code, "en-US", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }

    public static string CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            string normalized;
            lock (Sync)
            {
                normalized = ResolveCodeLocked(value);
                if (string.Equals(_currentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
                    return;
                _currentLanguage = normalized;
            }
            LanguageChanged?.Invoke();
        }
    }

    public static bool IsDefaultLanguage => string.Equals(_currentLanguage, DefaultLanguageCode, StringComparison.OrdinalIgnoreCase);
    public static bool IsEnglish => string.Equals(_currentLanguage, "en-US", StringComparison.OrdinalIgnoreCase);

    public static LocalePack CurrentPack => GetPack(_currentLanguage);

    public static LocalePack GetPack(string? code)
    {
        lock (Sync)
        {
            var resolved = ResolveCodeLocked(code);
            if (_packs.TryGetValue(resolved, out var p)) return p;
            if (_packs.TryGetValue(DefaultLanguageCode, out var def)) return def;
            return _packs.Values.FirstOrDefault() ?? new LocalePack { Code = DefaultLanguageCode, IsDefault = true };
        }
    }

    public static string NextToggleLanguage()
    {
        lock (Sync)
        {
            if (string.Equals(_currentLanguage, DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
            {
                if (_packs.ContainsKey("en-US")) return "en-US";
                var other = _packs.Values.FirstOrDefault(p => !p.IsDefault);
                return other?.Code ?? DefaultLanguageCode;
            }
            return DefaultLanguageCode;
        }
    }

    public static string GetToggleButtonBadge()
    {
        var target = GetPack(NextToggleLanguage());
        return string.IsNullOrWhiteSpace(target.ShortBadge) ? target.Code : target.ShortBadge;
    }

    public static string LanguageLabel(string? code)
    {
        var pack = GetPack(code);
        return string.IsNullOrWhiteSpace(pack.DisplayName) ? pack.Code : pack.DisplayName;
    }

    public static string ResolveDefaultLocaleDirectory()
    {
        var direct = Path.Combine(AppContext.BaseDirectory, "locales");
        if (Directory.Exists(direct)) return direct;

        // Walk up during local dev / test execution
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "locales");
            if (Directory.Exists(candidate)) return candidate;
        }
        return direct;
    }

    public static int ReloadFromDirectory(string directory)
    {
        var loaded = new Dictionary<string, LocalePack>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var pack = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(file), JsonOptions);
                    if (pack is null || string.IsNullOrWhiteSpace(pack.Code)) continue;
                    pack.Strings = new Dictionary<string, string>(pack.Strings ?? [], StringComparer.Ordinal);
                    pack.UiMap = new Dictionary<string, string>(pack.UiMap ?? [], StringComparer.Ordinal);
                    pack.Fragments ??= [];
                    loaded[pack.Code] = pack;
                }
                catch
                {
                    // Skip malformed file at runtime; ValidateLocaleDirectory catches & fails CI gate.
                }
            }
        }

        if (!loaded.ContainsKey(DefaultLanguageCode))
        {
            loaded[DefaultLanguageCode] = new LocalePack
            {
                Code = DefaultLanguageCode,
                DisplayName = "简体中文 (ZH)",
                ShortBadge = "中文",
                IsDefault = true
            };
        }

        var changed = false;
        lock (Sync)
        {
            _packs = loaded;
            _loadedDirectory = directory;
            var resolved = ResolveCodeLocked(_currentLanguage);
            if (!string.Equals(_currentLanguage, resolved, StringComparison.OrdinalIgnoreCase))
            {
                _currentLanguage = resolved;
                changed = true;
            }
        }
        if (changed) LanguageChanged?.Invoke();
        return loaded.Count;
    }

    private static string ResolveCodeLocked(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && _packs.TryGetValue(requested.Trim(), out var exact))
            return exact.Code;
        // Prefix fallback (e.g. "en" -> "en-US")
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var pref = requested.Trim().Split('-')[0];
            var match = _packs.Values.FirstOrDefault(p => p.Code.StartsWith(pref + "-", StringComparison.OrdinalIgnoreCase) || string.Equals(p.Code, pref, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Code;
        }
        return DefaultLanguageCode;
    }

    /// <summary>Looks up a semantic key in the active (or specified) language pack with fallback to default pack.</summary>
    public static string T(string key, string? langCode = null)
    {
        if (string.IsNullOrEmpty(key)) return "";
        lock (Sync)
        {
            var code = ResolveCodeLocked(langCode ?? _currentLanguage);
            if (_packs.TryGetValue(code, out var pack) && pack.Strings.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
                return val;
            if (_packs.TryGetValue(DefaultLanguageCode, out var def) && def.Strings.TryGetValue(key, out var defVal) && !string.IsNullOrEmpty(defVal))
                return defVal;
            return key;
        }
    }

    /// <summary>Safe formatted lookup using {0}/{1} placeholders in the active language.</summary>
    public static string F(string key, params object[] args) => FFor(_currentLanguage, key, args);

    /// <summary>Safe formatted lookup using {0}/{1} placeholders in a specific language.</summary>
    public static string FFor(string? langCode, string key, params object[] args)
    {
        var template = T(key, langCode);
        if (args is null || args.Length == 0) return template;
        try { return string.Format(CultureInfo.InvariantCulture, template, args); }
        catch (FormatException) { return template; }
    }

    /// <summary>Formats canonical internal verdict tokens ("OK", "NG", "未测出", "参考", "警告OK") into localized display text.</summary>
    public static string VerdictDisplay(string? rawVerdict, bool hasWarning = false, string? langCode = null)
    {
        var v = rawVerdict ?? "";
        if (v == "OK" && hasWarning) return T("verdict.warn_ok", langCode);
        return v switch
        {
            "OK" => T("verdict.ok", langCode),
            "NG" => T("verdict.ng", langCode),
            "警告OK" => T("verdict.warn_ok", langCode),
            "未测出" => T("verdict.fail", langCode),
            "参考" => T("verdict.ref", langCode),
            _ => v
        };
    }

    public static bool ContainsCjk(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (var ch in s)
            if (ch is >= '\u4E00' and <= '\u9FFF') return true;
        return false;
    }

    /// <summary>
    /// Attempts to translate a Chinese UI literal using the active (or specified) external locale pack.
    /// Returns true if an explicit exact/dynamic/fragment mapping matched (even when identical Kanji is valid in ja-JP).
    /// </summary>
    public static bool TryTranslateUi(string sourceZh, out string translated, string? langCode = null)
    {
        if (string.IsNullOrWhiteSpace(sourceZh) || !ContainsCjk(sourceZh))
        {
            translated = sourceZh;
            return true;
        }
        var pack = GetPack(langCode ?? _currentLanguage);
        if (pack.IsDefault)
        {
            translated = sourceZh;
            return true;
        }

        var trimmed = sourceZh.Trim();
        if (pack.UiMap.TryGetValue(trimmed, out var exact))
        {
            translated = exact;
            return true;
        }

        if (trimmed.Contains('\n'))
        {
            var lines = trimmed.Split('\n');
            var allMatched = true;
            var parts = new string[lines.Length];
            for (var i = 0; i < lines.Length; i++)
            {
                if (!TryTranslateUi(lines[i].TrimEnd('\r'), out parts[i], pack.Code))
                    allMatched = false;
            }
            var joined = string.Join("\n", parts);
            if (allMatched || !string.Equals(joined, trimmed, StringComparison.Ordinal))
            {
                translated = joined;
                return true;
            }
        }

        if (TryTranslateDynamic(trimmed, pack, out var dyn))
        {
            translated = dyn;
            return true;
        }

        var res = trimmed;
        foreach (var frag in pack.Fragments)
        {
            if (!string.IsNullOrEmpty(frag.Source) && res.Contains(frag.Source, StringComparison.Ordinal))
                res = res.Replace(frag.Source, frag.Target, StringComparison.Ordinal);
        }
        if (!string.Equals(res, trimmed, StringComparison.Ordinal))
        {
            translated = res;
            return true;
        }

        translated = sourceZh;
        return false;
    }

    /// <summary>Translates a legacy Chinese UI string using the active (or specified) external locale pack.</summary>
    public static string TranslateUi(string sourceZh, string? langCode = null)
    {
        TryTranslateUi(sourceZh, out var translated, langCode);
        return translated;
    }

    private static bool TryTranslateDynamic(string s, LocalePack pack, out string result)
    {
        string Tk(string key) => T(key, pack.Code);
        string Fk(string key, params object[] args) => FFor(pack.Code, key, args);

        if (s.StartsWith("闪测工作台 — ", StringComparison.Ordinal))
        {
            result = Fk("dyn.window_title", TranslateUi(s[8..], pack.Code));
            return true;
        }
        if (s.StartsWith("单位 · ", StringComparison.Ordinal))
        {
            var u = s[5..];
            result = Fk("dyn.unit", u == "按匹配程序" ? Tk("dyn.per_program") : u);
            return true;
        }
        if (s.StartsWith("定位 · ", StringComparison.Ordinal))
        {
            var rest = s[5..];
            if (rest.StartsWith("多工件(", StringComparison.Ordinal))
            {
                result = Fk("dyn.pattern_multi", rest[3..]);
                return true;
            }
            result = Fk("dyn.pattern", TranslateUi(rest, pack.Code));
            return true;
        }
        if (s.StartsWith("多模板识别 · ", StringComparison.Ordinal))
        {
            result = Fk("dyn.model_recog", s[8..].Replace(" 型号", " " + Tk("dyn.models_unit"), StringComparison.Ordinal));
            return true;
        }
        if (s.StartsWith("基准 · ", StringComparison.Ordinal))
        {
            result = Fk("dyn.datum", TranslateUi(s[5..], pack.Code));
            return true;
        }
        if (s.StartsWith("调A:", StringComparison.Ordinal)) { result = Fk("dyn.edit_a", s[3..]); return true; }
        if (s.StartsWith("调B:", StringComparison.Ordinal)) { result = Fk("dyn.edit_b", s[3..]); return true; }
        if (s.StartsWith("实测 ", StringComparison.Ordinal))
        {
            var body = s[3..]
                .Replace("警告OK", Tk("verdict.warn_ok"), StringComparison.Ordinal)
                .Replace("未测出", Tk("verdict.fail"), StringComparison.Ordinal);
            result = Fk("dyn.measured", body);
            return true;
        }
        if (s.StartsWith("实时预览 · ", StringComparison.Ordinal)) { result = Fk("dyn.live_preview", s[7..]); return true; }
        if (s.StartsWith("带警告 · ", StringComparison.Ordinal)) { result = Fk("dyn.with_warning", TranslateUi(s[6..], pack.Code)); return true; }
        if (s.StartsWith("实时相机 · ", StringComparison.Ordinal))
        {
            var desc = s[7..]
                .Replace("高精度", Tk("dyn.lens_high"), StringComparison.Ordinal)
                .Replace("广角", Tk("dyn.lens_wide"), StringComparison.Ordinal);
            result = Fk("dyn.live_cam", desc);
            return true;
        }
        if (s.StartsWith("清晰度 ", StringComparison.Ordinal)) { result = Fk("dyn.focus", s[4..]); return true; }
        if (s.StartsWith("设定试测：", StringComparison.Ordinal)) { result = Fk("dyn.trial_saved", s[5..]); return true; }
        if (s.StartsWith("已记录：", StringComparison.Ordinal)) { result = Fk("dyn.record_saved", s[4..]); return true; }
        if (s.StartsWith("单品结果：", StringComparison.Ordinal)) { result = Fk("dyn.single_saved", s[5..]); return true; }
        if (s.StartsWith("当前程序：", StringComparison.Ordinal)) { result = Fk("dyn.current_program", s[5..]); return true; }
        if (s.StartsWith("待测图像：", StringComparison.Ordinal)) { result = Fk("dyn.test_image", s[5..]); return true; }
        if (s.StartsWith("待监控 ", StringComparison.Ordinal)) { result = Fk("dyn.hot_standby", s[4..]); return true; }
        if (s.StartsWith("监控中 ", StringComparison.Ordinal)) { result = Fk("dyn.hot_watching", s[4..]); return true; }
        if (s.StartsWith("未测出 · ", StringComparison.Ordinal)) { result = Fk("dyn.fail_detail", TranslateUi(s[6..], pack.Code)); return true; }
        if (s.StartsWith("项目逐段明细 — ", StringComparison.Ordinal)) { result = Fk("dyn.sample_details_title", s[9..]); return true; }
        if (s.StartsWith("测量设定的整合 — ", StringComparison.Ordinal)) { result = Fk("dyn.integration_title", s[10..]); return true; }
        if (s.StartsWith("自动测量 — ", StringComparison.Ordinal)) { result = Fk("dyn.auto_measure_title", TranslateUi(s[7..], pack.Code)); return true; }
        if (s.Contains(" ms · 定位 ", StringComparison.Ordinal))
        {
            result = s.Replace(" · 定位 ", " · " + Tk("dyn.align_short") + " ", StringComparison.Ordinal);
            return true;
        }
        if (s.StartsWith("多工件 ", StringComparison.Ordinal) && s.Contains(" 件", StringComparison.Ordinal))
        {
            result = s.Replace("多工件 ", Tk("dyn.multi_short") + " ", StringComparison.Ordinal)
                      .Replace(" 件", " " + Tk("dyn.pcs_unit"), StringComparison.Ordinal)
                      .Replace(" · 跳残件 ", " · " + Tk("dyn.skipped_short") + " ", StringComparison.Ordinal);
            return true;
        }

        var cntMatch = CountsRegex().Match(s);
        if (cntMatch.Success)
        {
            result = Fk("dyn.counts", cntMatch.Groups[1].Value, cntMatch.Groups[2].Value);
            return true;
        }

        var stepMatch = StepRegex().Match(s);
        if (stepMatch.Success)
        {
            result = Fk("dyn.step", TranslateUi(stepMatch.Groups[1].Value, pack.Code), stepMatch.Groups[2].Value, stepMatch.Groups[3].Value);
            return true;
        }

        var grayMatch = GrayRegex().Match(s);
        if (grayMatch.Success)
        {
            result = s.Replace("灰度 ", Tk("dyn.gray") + " ", StringComparison.Ordinal);
            return true;
        }

        result = "";
        return false;
    }

    /// <summary>Commercial CI validator: verifies JSON schema, key parity, placeholder parity, and CJK cleanliness across all packs.</summary>
    public static LocaleValidationReport ValidateLocaleDirectory(string directory)
    {
        var issues = new List<LocaleValidationIssue>();
        var packs = new Dictionary<string, LocalePack>(StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(directory))
        {
            issues.Add(new("*", "missing-dir", "", $"Locale directory not found: {directory}"));
            return new(directory, [], 0, issues);
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var pack = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(file), JsonOptions);
                if (pack is null || string.IsNullOrWhiteSpace(pack.Code))
                {
                    issues.Add(new(Path.GetFileName(file), "schema", "", "Missing required 'code' property."));
                    continue;
                }
                if (string.IsNullOrWhiteSpace(pack.DisplayName))
                    issues.Add(new(pack.Code, "schema", "displayName", "Missing 'displayName'."));
                if (string.IsNullOrWhiteSpace(pack.ShortBadge))
                    issues.Add(new(pack.Code, "schema", "shortBadge", "Missing 'shortBadge'."));
                packs[pack.Code] = pack;
            }
            catch (Exception ex)
            {
                issues.Add(new(Path.GetFileName(file), "json-parse", "", ex.Message));
            }
        }

        if (!packs.TryGetValue(DefaultLanguageCode, out var basePack))
        {
            issues.Add(new(DefaultLanguageCode, "missing-base", "", $"Base locale '{DefaultLanguageCode}.json' is missing."));
            return new(directory, packs.Keys.OrderBy(k => k).ToList(), 0, issues);
        }

        foreach (var (code, pack) in packs)
        {
            foreach (var (k, v) in pack.Strings)
            {
                if (string.IsNullOrWhiteSpace(v))
                    issues.Add(new(code, "empty-value", k, "Empty string value."));
            }

            if (string.Equals(code, DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
                continue;

            // 1. Key parity against base locale
            foreach (var baseKey in basePack.Strings.Keys)
            {
                if (!pack.Strings.ContainsKey(baseKey))
                    issues.Add(new(code, "missing-key", baseKey, $"Key '{baseKey}' exists in {DefaultLanguageCode} but is missing in {code}."));
            }
            foreach (var extraKey in pack.Strings.Keys)
            {
                if (!basePack.Strings.ContainsKey(extraKey))
                    issues.Add(new(code, "orphan-key", extraKey, $"Key '{extraKey}' exists in {code} but not in {DefaultLanguageCode}."));
            }

            // 2. Placeholder {0}/{1} parity check
            foreach (var (k, baseVal) in basePack.Strings)
            {
                if (!pack.Strings.TryGetValue(k, out var targetVal)) continue;
                var basePh = ExtractPlaceholders(baseVal);
                var targetPh = ExtractPlaceholders(targetVal);
                if (!basePh.SetEquals(targetPh))
                    issues.Add(new(code, "placeholder-mismatch", k,
                        $"Placeholders mismatch: {DefaultLanguageCode}=[{string.Join(",", basePh)}] vs {code}=[{string.Join(",", targetPh)}]."));
            }

            // 3. CJK leak check on English pack values
            if (string.Equals(code, "en-US", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (k, v) in pack.Strings)
                {
                    if (ContainsCjk(v))
                        issues.Add(new(code, "cjk-in-english", k, $"English string contains CJK characters: '{v}'"));
                }
                foreach (var (k, v) in pack.UiMap)
                {
                    if (string.IsNullOrWhiteSpace(v))
                        issues.Add(new(code, "empty-uimap", k, "Empty uiMap translation."));
                    else if (k != "界面语言 (Language)" && ContainsCjk(v))
                        issues.Add(new(code, "cjk-in-english-uimap", k, $"English uiMap value contains CJK characters: '{v}'"));
                }
            }
        }

        return new(directory, packs.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(), basePack.Strings.Count, issues);
    }

    private static HashSet<int> ExtractPlaceholders(string s)
    {
        var set = new HashSet<int>();
        if (string.IsNullOrEmpty(s)) return set;
        foreach (Match m in PlaceholderRegex().Matches(s))
        {
            if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                set.Add(idx);
        }
        return set;
    }

    [GeneratedRegex(@"^合格\s+(\d+)\s+其他\s+(\d+)$")]
    private static partial Regex CountsRegex();

    [GeneratedRegex(@"^(.+?)\s*·\s*第\s*(\d+)/(\d+)\s*步$")]
    private static partial Regex StepRegex();

    [GeneratedRegex(@"灰度\s+\d+")]
    private static partial Regex GrayRegex();

    [GeneratedRegex(@"(?<!\{)\{(\d+)(?:,[^}:]+)?(?::[^}]+)?\}(?!\})")]
    private static partial Regex PlaceholderRegex();
}
