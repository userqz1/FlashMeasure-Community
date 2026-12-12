using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.App;

/// <summary>
/// Data-driven WPF visual &amp; logical tree localizer powered by external locales/*.json via LocalizationManager.
/// Losslessly caches Chinese originals per control and tracks dynamic text updates (e.g. VerdictText "待测量" -&gt; "OK")
/// so switching between any number of external language packs is instant and clean.
/// </summary>
public static class WpfLocalizer
{
    private static bool _hookInstalled;

    private static readonly DependencyProperty OriginalTextProperty =
        DependencyProperty.RegisterAttached("OriginalText", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalToolTipProperty =
        DependencyProperty.RegisterAttached("OriginalToolTip", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalTitleProperty =
        DependencyProperty.RegisterAttached("OriginalTitle", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty OriginalColHeaderProperty =
        DependencyProperty.RegisterAttached("OriginalColHeader", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty LastTranslatedProperty =
        DependencyProperty.RegisterAttached("LastTranslated", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty LastTranslatedTipProperty =
        DependencyProperty.RegisterAttached("LastTranslatedTip", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty LastTranslatedTitleProperty =
        DependencyProperty.RegisterAttached("LastTranslatedTitle", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    private static readonly DependencyProperty LastTranslatedColHeaderProperty =
        DependencyProperty.RegisterAttached("LastTranslatedColHeader", typeof(string), typeof(WpfLocalizer), new PropertyMetadata(null));

    public static readonly DependencyProperty SkipProperty =
        DependencyProperty.RegisterAttached("Skip", typeof(bool), typeof(WpfLocalizer), new PropertyMetadata(false));

    public static void SetSkip(DependencyObject obj, bool value) => obj.SetValue(SkipProperty, value);
    public static bool GetSkip(DependencyObject obj) => (bool)obj.GetValue(SkipProperty);

    public static void InstallGlobalHook()
    {
        if (_hookInstalled) return;
        _hookInstalled = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Window win)
            {
                ClampToWorkArea(win);
                Apply(win);
            }
        }));
        LocalizationManager.LanguageChanged += () =>
        {
            var app = Application.Current;
            if (app is null) return;
            foreach (Window win in app.Windows)
            {
                try { Apply(win); } catch { }
            }
        };
    }

    /// <summary>Clamps any visible window cleanly inside the active monitor WorkArea so high-DPI laptops never clip footers or title bars.</summary>
    public static void ClampToWorkArea(Window win)
    {
        if (win is null || win.WindowState == WindowState.Maximized) return;
        // Skip off-screen hidden verification windows
        if (win.Left < -5000 || win.Top < -5000) return;
        var wa = SystemParameters.WorkArea;
        if (wa.Width < 320 || wa.Height < 240) return;
        var maxW = Math.Max(320, wa.Width - 16);
        var maxH = Math.Max(240, wa.Height - 16);
        if (win.MinWidth > maxW) win.MinWidth = maxW;
        if (win.MinHeight > maxH) win.MinHeight = maxH;
        if (!double.IsNaN(win.Width) && win.Width > maxW) win.Width = maxW;
        if (!double.IsNaN(win.Height) && win.Height > maxH) win.Height = maxH;
        if (win.ActualWidth > maxW) win.Width = maxW;
        if (win.ActualHeight > maxH) win.Height = maxH;
        var w = !double.IsNaN(win.Width) && win.Width > 0 ? win.Width : win.ActualWidth;
        var h = !double.IsNaN(win.Height) && win.Height > 0 ? win.Height : win.ActualHeight;
        if (w > 0 && win.Left + w > wa.Right) win.Left = Math.Max(wa.Left, wa.Right - w);
        if (h > 0 && win.Top + h > wa.Bottom) win.Top = Math.Max(wa.Top, wa.Bottom - h);
        if (win.Left < wa.Left) win.Left = wa.Left;
        if (win.Top < wa.Top) win.Top = wa.Top;
    }

    public static bool ContainsCjk(string? s) => LocalizationManager.ContainsCjk(s);

    public static string Translate(string zh) => LocalizationManager.TranslateUi(zh);

    /// <summary>Applies active external locale pack to a Window or control subtree (losslessly caches Chinese originals).</summary>
    public static void Apply(DependencyObject root)
    {
        if (root is null) return;
        var translate = !LocalizationManager.IsDefaultLanguage;

        if (root is Window win)
        {
            var origTitle = GetOrCache(win, OriginalTitleProperty, LastTranslatedTitleProperty, win.Title);
            if (!string.IsNullOrEmpty(origTitle))
            {
                var next = translate ? Translate(origTitle) : origTitle;
                win.Title = next;
                win.SetValue(LastTranslatedTitleProperty, translate ? next : null);
            }
        }

        ApplyRecursive(root, translate, new HashSet<DependencyObject>());
    }

    private static void ApplyRecursive(DependencyObject obj, bool translate, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(obj) || GetSkip(obj)) return;

        if (obj is FrameworkElement fe)
        {
            if (fe.ToolTip is string tipStr)
            {
                var orig = GetOrCache(fe, OriginalToolTipProperty, LastTranslatedTipProperty, tipStr);
                if (!string.IsNullOrEmpty(orig))
                {
                    var next = translate ? Translate(orig) : orig;
                    fe.ToolTip = next;
                    fe.SetValue(LastTranslatedTipProperty, translate ? next : null);
                }
            }
            if (fe.ContextMenu is { } cm)
                ApplyRecursive(cm, translate, visited);
        }

        switch (obj)
        {
            case TextBlock tb when tb.TemplatedParent is not ContentPresenter && !HasBinding(tb, TextBlock.TextProperty):
            {
                var orig = GetOrCache(tb, OriginalTextProperty, LastTranslatedProperty, tb.Text);
                if (!string.IsNullOrEmpty(orig))
                {
                    var next = translate ? Translate(orig) : orig;
                    tb.Text = next;
                    tb.SetValue(LastTranslatedProperty, translate ? next : null);
                }
                break;
            }
            case HeaderedItemsControl hic when hic.Header is string hdrStr:
            {
                var orig = GetOrCache(hic, OriginalTextProperty, LastTranslatedProperty, hdrStr);
                if (!string.IsNullOrEmpty(orig))
                {
                    var next = translate ? Translate(orig) : orig;
                    hic.Header = next;
                    hic.SetValue(LastTranslatedProperty, translate ? next : null);
                }
                break;
            }
            case HeaderedContentControl hcc when hcc.Header is string hdrStr:
            {
                var orig = GetOrCache(hcc, OriginalTextProperty, LastTranslatedProperty, hdrStr);
                if (!string.IsNullOrEmpty(orig))
                {
                    var next = translate ? Translate(orig) : orig;
                    hcc.Header = next;
                    hcc.SetValue(LastTranslatedProperty, translate ? next : null);
                }
                break;
            }
            case ContentControl cc when cc is not Window and not ScrollViewer and not GroupBox and not TabItem && cc.Content is string contentStr && !HasBinding(cc, ContentControl.ContentProperty):
            {
                var orig = GetOrCache(cc, OriginalTextProperty, LastTranslatedProperty, contentStr);
                if (!string.IsNullOrEmpty(orig))
                {
                    var next = translate ? Translate(orig) : orig;
                    cc.Content = next;
                    cc.SetValue(LastTranslatedProperty, translate ? next : null);
                }
                // Do NOT walk into the Button/CheckBox's visual template ContentPresenter TextBlock,
                // otherwise setting TextBlock.Text locally permanently blocks dynamic Content updates!
                return;
            }
            case DataGrid dg:
            {
                foreach (var col in dg.Columns)
                {
                    if (col.Header is string ch)
                    {
                        var orig = GetOrCache(col, OriginalColHeaderProperty, LastTranslatedColHeaderProperty, ch);
                        if (!string.IsNullOrEmpty(orig))
                        {
                            var next = translate ? Translate(orig) : orig;
                            col.Header = next;
                            col.SetValue(LastTranslatedColHeaderProperty, translate ? next : null);
                        }
                    }
                }
                break;
            }
        }

        foreach (var child in LogicalTreeHelper.GetChildren(obj))
        {
            if (child is DependencyObject dep) ApplyRecursive(dep, translate, visited);
        }

        if (obj is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var count = VisualTreeHelper.GetChildrenCount(obj);
            for (var i = 0; i < count; i++)
            {
                var vChild = VisualTreeHelper.GetChild(obj, i);
                if (vChild is not null) ApplyRecursive(vChild, translate, visited);
            }
        }
    }

    private static bool HasBinding(DependencyObject obj, DependencyProperty prop)
        => System.Windows.Data.BindingOperations.GetBindingExpressionBase(obj, prop) is not null;

    private static string? GetOrCache(DependencyObject obj, DependencyProperty origProp, DependencyProperty lastTransProp, string? current)
    {
        var cached = obj.GetValue(origProp) as string;
        var lastTrans = obj.GetValue(lastTransProp) as string;
        if (!string.IsNullOrEmpty(cached))
        {
            if (string.IsNullOrEmpty(current))
            {
                obj.ClearValue(origProp);
                obj.ClearValue(lastTransProp);
                return null;
            }
            var matchesKnown = string.Equals(current, cached, StringComparison.Ordinal) ||
                               (!string.IsNullOrEmpty(lastTrans) && string.Equals(current, lastTrans, StringComparison.Ordinal));
            if (!matchesKnown)
            {
                if (ContainsCjk(current))
                {
                    obj.SetValue(origProp, current);
                    obj.ClearValue(lastTransProp);
                    return current;
                }
                obj.ClearValue(origProp);
                obj.ClearValue(lastTransProp);
                return null;
            }
            return cached;
        }
        if (string.IsNullOrEmpty(current) || !ContainsCjk(current)) return null;
        obj.SetValue(origProp, current);
        return current;
    }
}
