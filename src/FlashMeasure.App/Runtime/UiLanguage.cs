using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.App;

/// <summary>
/// Application facade over FlashMeasure.Core.Localization.LocalizationManager (external locales/*.json packs).
/// Provides semantic key lookup (T / F), XAML MarkupExtension ({local:Loc key}), and auto-localized dialogs (UiDialog).
/// </summary>
public static class UiStrings
{
    public static event Action? LanguageChanged
    {
        add => LocalizationManager.LanguageChanged += value;
        remove => LocalizationManager.LanguageChanged -= value;
    }

    public static bool IsDefaultLanguage => LocalizationManager.IsDefaultLanguage;
    public static bool IsEnglish => LocalizationManager.IsEnglish;
    public static IReadOnlyList<LocalePack> AvailableLanguages => LocalizationManager.AvailableLanguages;

    public static string CurrentLanguage
    {
        get => LocalizationManager.CurrentLanguage;
        set => LocalizationManager.CurrentLanguage = value;
    }

    /// <summary>Semantic key lookup from external locales/*.json.</summary>
    public static string T(string key) => LocalizationManager.T(key);

    /// <summary>Formatted semantic key lookup ({0}, {1}...) from external locales/*.json.</summary>
    public static string F(string key, params object[] args) => LocalizationManager.F(key, args);

    /// <summary>Inline zh/en fallback helper (for non-default locales translates via active pack, preserving identical Kanji mappings).</summary>
    public static string L(string zh, string en)
    {
        if (LocalizationManager.IsDefaultLanguage) return zh;
        if (LocalizationManager.IsEnglish) return en;
        return LocalizationManager.TryTranslateUi(zh, out var mapped) ? mapped : en;
    }

    public static string NextToggleLanguage() => LocalizationManager.NextToggleLanguage();
    public static string GetToggleButtonBadge() => LocalizationManager.GetToggleButtonBadge();
    public static string LanguageLabel(string code) => LocalizationManager.LanguageLabel(code);
}

/// <summary>Observable indexer backing live XAML localization bindings: {local:Loc btn.measure}.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    private Loc()
    {
        LocalizationManager.LanguageChanged += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => LocalizationManager.T(key);
}

/// <summary>
/// Commercial WPF XAML MarkupExtension for live-updating semantic localization keys:
/// &lt;Button Content="{local:Loc btn.measure}"/&gt;
/// </summary>
[MarkupExtensionReturnType(typeof(BindingExpression))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = "";

    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay
        };
        return binding.ProvideValue(serviceProvider);
    }
}

/// <summary>Centralized MessageBox wrapper that automatically translates message &amp; title under non-default locales.</summary>
public static class UiDialog
{
    public static MessageBoxResult Show(Window? owner, string message, string caption, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.Information)
    {
        var msg = LocalizationManager.IsDefaultLanguage ? message : LocalizationManager.TranslateUi(message);
        var cap = LocalizationManager.IsDefaultLanguage ? caption : LocalizationManager.TranslateUi(caption);
        return owner is not null && owner.IsLoaded
            ? MessageBox.Show(owner, msg, cap, buttons, icon)
            : MessageBox.Show(msg, cap, buttons, icon);
    }

    public static MessageBoxResult Show(string message, string caption, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.Warning)
        => Show(null, message, caption, buttons, icon);
}
