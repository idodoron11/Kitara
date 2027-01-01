using Avalonia;
using Avalonia.Controls;
using Kitara.Settings;

namespace Kitara.App.Frame;

/// <summary>
/// The <b>UI state</b> values that keep one window's place: its position always, and for a
/// resizable window its size and whether it was maximised.
/// </summary>
public sealed record RememberedPlacement(Setting<WindowPosition?> Position, Setting<WindowSize>? Size = null, Setting<bool>? Maximised = null)
{
    public static RememberedPlacement MainWindow { get; } =
        new(UiStateSettings.MainWindowPosition, UiStateSettings.MainWindowSize, UiStateSettings.MainWindowMaximised);

    public static RememberedPlacement Preferences { get; } = new(UiStateSettings.PreferencesWindowPosition);

    public static RememberedPlacement ToolbarEditor { get; } = new(UiStateSettings.ToolbarEditorWindowPosition);

    public static RememberedPlacement Equaliser { get; } = new(UiStateSettings.EqualiserWindowPosition);
}

/// <summary>
/// Keeps a window's place as <b>UI state</b>: it opens where it was when it last closed, at the size
/// it had then, maximised again if it was. A window closed while maximised or minimised keeps the
/// place and size it had before, so restoring it puts it back there. A remembered place is checked
/// against the screens connected now: a window with too little on any working area to grab (its
/// monitor is gone, or the layout changed) opens centred on the primary screen instead, shrunk to
/// fit if it is larger. With no remembered place, the window's own startup location applies.
/// </summary>
public static class WindowPlacement
{
    /// <summary>
    /// How much of a window, in device-independent pixels each way, must be on one working area for
    /// it to open where it was: enough to grab and drag. A smaller window must be wholly on it.
    /// </summary>
    public const double GrabSize = 48;

    /// <summary>
    /// Places <paramref name="window"/> from <paramref name="placement"/> now and saves its place
    /// there when it closes. Call before it is shown. <paramref name="screens"/> defaults to the
    /// screens the windowing platform reports.
    /// </summary>
    public static void Attach(Window window, ISettingsStore settings, RememberedPlacement placement, IScreenList? screens = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(placement);
        if (placement.Size is { } sizeSetting)
        {
            var size = settings.Get(sizeSetting);
            window.Width = size.Width;
            window.Height = size.Height;
        }

        if (settings.Get(placement.Position) is { } stored)
        {
            var size = new Size(Known(window.Width), Known(window.Height));
            var (position, fitted) = OnScreen(new PixelPoint(stored.X, stored.Y), size, (screens ?? new PlatformScreenList(window)).All);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = position;
            if (fitted != size)
            {
                window.Width = fitted.Width;
                window.Height = fitted.Height;
            }
        }

        if (placement.Maximised is { } maximised && settings.Get(maximised)) window.WindowState = WindowState.Maximized;
        _ = new Tracker(window, settings, placement);
    }

    private static double Known(double length) => double.IsNaN(length) ? 0 : length;

    /// <summary>
    /// Where a window of <paramref name="size"/> at <paramref name="position"/> opens: there, if
    /// enough of it is on a working area; else centred on the primary screen's working area, and no
    /// larger than it.
    /// </summary>
    private static (PixelPoint Position, Size Size) OnScreen(PixelPoint position, Size size, IReadOnlyList<ScreenArea> screens)
    {
        if (screens.Count == 0 || screens.Any(s => CanGrab(position, size, s))) return (position, size);
        var primary = screens.FirstOrDefault(s => s.IsPrimary) ?? screens[0];
        var area = primary.WorkingArea;
        var fitted = new Size(Math.Min(size.Width, area.Width / primary.Scaling), Math.Min(size.Height, area.Height / primary.Scaling));
        var pixels = PixelSize.FromSize(fitted, primary.Scaling);
        return (new PixelPoint(area.X + ((area.Width - pixels.Width) / 2), area.Y + ((area.Height - pixels.Height) / 2)), fitted);
    }

    private static bool CanGrab(PixelPoint position, Size size, ScreenArea screen)
    {
        var window = new PixelRect(position, PixelSize.FromSize(size, screen.Scaling));
        var onScreen = window.Intersect(screen.WorkingArea);
        var grab = (int)Math.Round(GrabSize * screen.Scaling);
        return onScreen.Width > 0 && onScreen.Height > 0
            && onScreen.Width >= Math.Min(grab, window.Width) && onScreen.Height >= Math.Min(grab, window.Height);
    }

    /// <summary>Follows the window's place while it is neither maximised nor minimised, and saves it when the window closes.</summary>
    private sealed class Tracker
    {
        private readonly Window _window;
        private PixelPoint? _position;
        private Size? _size;
        private WindowState _stateBeforeMinimise;

        public Tracker(Window window, ISettingsStore settings, RememberedPlacement placement)
        {
            _window = window;
            _stateBeforeMinimise = window.WindowState;
            window.Opened += (_, _) => Follow();
            window.PositionChanged += (_, _) => Follow();
            window.PropertyChanged += (_, e) =>
            {
                if (e.Property == TopLevel.ClientSizeProperty) Follow();
                else if (e.Property == Window.WindowStateProperty && window.WindowState != WindowState.Minimized) _stateBeforeMinimise = window.WindowState;
            };
            window.Closed += (_, _) =>
            {
                if (_position is { } position) settings.Set(placement.Position, new WindowPosition(position.X, position.Y));
                if (placement.Size is { } size && _size is { } normalSize) settings.Set(size, new WindowSize(normalSize.Width, normalSize.Height));
                if (placement.Maximised is { } maximised) settings.Set(maximised, _stateBeforeMinimise == WindowState.Maximized);
            };
        }

        private void Follow()
        {
            if (_window.WindowState != WindowState.Normal) return;
            _position = _window.Position;
            _size = _window.ClientSize;
        }
    }
}
