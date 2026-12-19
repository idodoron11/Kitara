using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Kitara.Settings;

namespace Kitara.App.Theme;

/// <summary>
/// Keeps the active <b>Theme</b> in step with the <b>Theme mode</b> and, under Follow system, with
/// the OS. Every window's content scope takes its theme variant from one application resource,
/// <see cref="ContentVariantKey"/>, so a switch reaches every open window at once, without a restart.
/// </summary>
public sealed class ActiveTheme : IDisposable
{
    /// <summary>The resource that holds the content scopes' theme variant: Light for Kitara Light, Dark for Kitara Dark.</summary>
    public const string ContentVariantKey = "K.ContentTheme";

    private readonly IResourceDictionary _resources;
    private readonly ISettingsStore _settings;
    private readonly ISystemTheme _system;

    /// <summary>Shows the <b>Theme</b> the stored mode picks now, and follows later changes.</summary>
    public ActiveTheme(IResourceDictionary resources, ISettingsStore settings, ISystemTheme system)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(system);
        _resources = resources;
        _settings = settings;
        _system = system;
        _settings.Changed += OnSettingsChanged;
        _system.Changed += OnSystemChanged;
        Update();
    }

    /// <summary>The <b>Theme</b> shown now.</summary>
    public BuiltInTheme Current { get; private set; }

    /// <summary>Shows <paramref name="theme"/> in every window whose content scope reads <paramref name="resources"/>.</summary>
    public static void Show(IResourceDictionary resources, BuiltInTheme theme)
    {
        ArgumentNullException.ThrowIfNull(resources);
        resources[ContentVariantKey] = theme == BuiltInTheme.KitaraDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _system.Changed -= OnSystemChanged;
    }

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (change.ChangedIds.Contains(ThemeSettings.Mode.Id)) OnUiThread(Update);
    }

    private void OnSystemChanged(object? sender, EventArgs e) => OnUiThread(Update);

    private void Update()
    {
        var theme = _settings.Get(ThemeSettings.Mode) switch
        {
            ThemeMode.KitaraDark => BuiltInTheme.KitaraDark,
            ThemeMode.FollowSystem when _system.IsDark => BuiltInTheme.KitaraDark,
            _ => BuiltInTheme.KitaraLight,
        };
        Current = theme;
        Show(_resources, theme);
    }

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
