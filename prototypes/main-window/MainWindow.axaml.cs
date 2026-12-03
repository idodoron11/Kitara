using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace KitaraProto;

public partial class MainWindow : Window
{
    static readonly (string Key, string Name, Func<Control> Make)[] Variants =
    [
        ("A", "Factory: filter panel + Album & Tracks", () => new VariantA()),
        ("B", "Navigator + column browser + track list", () => new VariantB()),
        ("C", "Tabs in caption, player on top, artwork", () => new VariantC()),
        ("D", "Owner's MusicBee: navigator + filter + browser + list", () => new VariantD()),
        ("F", "Config shell: MusicBee factory preset", () => new Layout.LayoutShell("MusicBee factory")),
        ("O", "Config shell: Owner preset", () => new Layout.LayoutShell("Owner")),
    ];

    /// <summary>One fake library for every variant and shell (the config shell's sessions keep selection in it).</summary>
    public static Shell? SharedShell { get; private set; }

    readonly Shell _shell;
    int _index;

    public MainWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            // Native caption bar and traffic lights; Kitara's caption row is not drawn (Look-and-feel fidelity bar, Q6).
            ExtendClientAreaToDecorationsHint = false;
            Title = "Kitara";
        }
        if (OperatingSystem.IsMacOS()) Hint.Text = "Cmd+← →  ·  Cmd+T theme  ·  F12 snapshot";
        var o = Program.Opts;
        Width = o.Width; Height = o.Height;
        Position = new PixelPoint(40, 40);
        if (o.InterFont) FontFamily = new Avalonia.Media.FontFamily("fonts:Inter#Inter");
        Scope.RequestedThemeVariant = o.Theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        _shell = SharedShell = new Shell(o.Albums);
        DataContext = _shell;
        _index = Math.Max(0, Array.FindIndex(Variants, v => v.Key == o.Variant));
        Show(_index);

        PrevVariant.Click += (_, _) => Show(_index - 1);
        NextVariant.Click += (_, _) => Show(_index + 1);
        ThemeBtn.Click += (_, _) => ToggleTheme();
        ArrangeBtn.Click += (_, _) => (Host.Content as Layout.LayoutShell)?.Session.OpenArrange();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);

        // Fake playback clock.
        DispatcherTimer.Run(() => { if (_shell.IsPlaying) _shell.Position = (_shell.Position + 1) % _shell.Current.Length.TotalSeconds; return true; }, TimeSpan.FromSeconds(1));

        if (o.ShotDir != null) Opened += async (_, _) => await ShootAll(o.ShotDir);
        if (o.ExerciseDir != null) Opened += async (_, _) => { await Task.Delay(800); if (Host.Content is Layout.LayoutShell ls) await Layout.Exercise.Run(this, ls, o.ExerciseDir); };
    }

    void Show(int i)
    {
        _index = (i + Variants.Length) % Variants.Length;
        Host.Content = Variants[_index].Make();
        VariantLabel.Text = $"{Variants[_index].Key}  ({Variants[_index].Name})";
        ThemeBtn.Content = IsDark ? "Kitara Dark" : "Kitara Light";
        ArrangeBtn.IsVisible = Host.Content is Layout.LayoutShell;
    }

    bool IsDark => Scope.RequestedThemeVariant == ThemeVariant.Dark;

    void ToggleTheme()
    {
        Scope.RequestedThemeVariant = IsDark ? ThemeVariant.Light : ThemeVariant.Dark;
        Show(_index);
    }

    static readonly KeyModifiers Cmd = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    void OnKey(object? s, KeyEventArgs e)
    {
        if (e.KeyModifiers == Cmd && e.Key == Key.Left) { Show(_index - 1); e.Handled = true; }
        else if (e.KeyModifiers == Cmd && e.Key == Key.Right) { Show(_index + 1); e.Handled = true; }
        else if (e.KeyModifiers == Cmd && e.Key == Key.T) { ToggleTheme(); e.Handled = true; }
        else if (e.Key == Key.F9) { (Host.Content as Layout.LayoutShell)?.Session.OpenArrange(); e.Handled = true; }
        else if (e.Key == Key.F12) { _ = Snapshot(Path.Combine(AppContext.BaseDirectory, "shots")); e.Handled = true; }
    }

    public async Task Snapshot(string dir, string? name = null)
    {
        Directory.CreateDirectory(dir);
        Switcher.IsVisible = false;
        await Task.Delay(300);
        var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
        using var bmp = new RenderTargetBitmap(size);
        bmp.Render(this);
        var theme = IsDark ? "dark" : "light";
        bmp.Save(Path.Combine(dir, name ?? $"{Variants[_index].Key}-{theme}-{size.Width}x{size.Height}.png"));
        Switcher.IsVisible = true;
    }

    async Task ShootAll(string dir)
    {
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Scope.RequestedThemeVariant = theme;
            for (int i = 0; i < Variants.Length; i++)
            {
                Show(i);
                await Task.Delay(700);
                await Snapshot(dir);
            }
        }
        Close();
    }

    // Custom caption bar: dragging empty caption space moves the window, double-click maximises.
    public void CaptionPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else BeginMoveDrag(e);
    }
}
