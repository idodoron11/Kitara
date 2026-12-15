using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.App.Features.Preferences;
using Kitara.Settings;

namespace Kitara.App.Theme;

/// <summary>The <b>Preferences</b> for the font Kitara's text is drawn in.</summary>
public static class FontSettings
{
    /// <summary>
    /// The base font family's name, on Layout (1). <b>Default</b>: empty, the OS UI font (Segoe UI,
    /// the macOS system font, the fontconfig default sans).
    /// </summary>
    public static readonly Setting<string> Family =
        Setting.Preference("layout.font.family", "", PreferencesJson.Default.String, PreferencesTab.Layout1);

    /// <summary>The base font size in points, on Layout (1). <b>Default</b>: 9 pt (12 px), the Windows UI font size.</summary>
    public static readonly Setting<double> Size =
        Setting.Preference("layout.font.size", 9.0, PreferencesJson.Default.Double, PreferencesTab.Layout1);

    /// <summary>
    /// The size to draw at for a stored <paramref name="points"/>: a size outside 6 to 36 pt (from
    /// a hand-edited file) reads as the <b>Default</b>.
    /// </summary>
    public static double UsableSize(double points) => points is >= 6 and <= 36 ? points : Size.Default;
}

/// <summary>
/// Keeps the base font in step with its <b>Preferences</b>. Every window takes its font family and
/// size from application resources, so a change reaches every open window at once, without a
/// restart; the frame's sizes and the track list's rows follow the font.
/// </summary>
public sealed class BaseFont : IDisposable
{
    /// <summary>The resource that holds the base font size in pixels, which every window's FontSize reads.</summary>
    public const string SizeKey = "K.FontSize";

    /// <summary>Fluent's font family for its controls and windows.</summary>
    private const string FluentFamilyKey = "ContentControlThemeFontFamily";

    /// <summary>Fluent's text size for buttons, combo boxes and menu items.</summary>
    private const string FluentControlSizeKey = "ControlContentThemeFontSize";

    /// <summary>Fluent's tooltip text size.</summary>
    private const string FluentToolTipSizeKey = "ToolTipContentThemeFontSize";

    private readonly IResourceDictionary _resources;
    private readonly ISettingsStore _settings;

    /// <summary>Shows the stored font now, and follows later changes.</summary>
    public BaseFont(IResourceDictionary resources, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(settings);
        _resources = resources;
        _settings = settings;
        _settings.Changed += OnSettingsChanged;
        Update();
    }

    /// <summary>Points to pixels at 96 DPI: 9 pt is 12 px.</summary>
    public static double PixelsFor(double points) => points * 96 / 72;

    /// <summary>
    /// Shows <paramref name="family"/> (empty for the OS UI font) at <paramref name="points"/> in
    /// every window that reads <paramref name="resources"/>.
    /// </summary>
    public static void Show(IResourceDictionary resources, string family, double points)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var pixels = PixelsFor(FontSettings.UsableSize(points));
        resources[FluentFamilyKey] = string.IsNullOrWhiteSpace(family) ? FontFamily.Default : new FontFamily(family);
        resources[SizeKey] = pixels;
        // Fluent draws its controls' text at 14 px beside the 12 px body text; they keep that ratio.
        resources[FluentControlSizeKey] = Math.Round(pixels * 14 / 12, 2);
        resources[FluentToolTipSizeKey] = pixels;
    }

    public void Dispose() => _settings.Changed -= OnSettingsChanged;

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (change.ChangedIds.Contains(FontSettings.Family.Id) || change.ChangedIds.Contains(FontSettings.Size.Id)) OnUiThread(Update);
    }

    private void Update() => Show(_resources, _settings.Get(FontSettings.Family), _settings.Get(FontSettings.Size));

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
