using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The main window, headless, with real Playback and Audio over capture output.</summary>
public sealed class MainWindowTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;

    public MainWindowTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
    }

    public void Dispose()
    {
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static void UiWaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    [AvaloniaFact]
    public async Task The_player_bar_shows_the_open_files_name_and_its_button_pauses_on_click()
    {
        var path = TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 96_000);
        using var viewModel = new MainWindowViewModel(_player);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();

        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing && viewModel.PlayerBar.IsPlaying, "playing");

        var name = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "FileNameText");
        Assert.Equal("Some Song.wav", name.Text);

        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PlayPauseButton");
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);

        UiWaitUntil(() => _player.Current.State == PlayerState.Paused, "paused by the click");
        window.Close();
    }
    // The PlayerFlat progress bar rows of the factory skin table (ticket 09 turns them into tokens).
    private static readonly (byte R, byte G, byte B) Fill = (0x64, 0x64, 0x64);
    private static readonly (byte R, byte G, byte B) Track = (0xC1, 0xC1, 0xC1);

    private (MainWindow Window, MainWindowViewModel ViewModel) ShowWindow()
    {
        var viewModel = new MainWindowViewModel(_player);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        return (window, viewModel);
    }

    /// <summary>Opens a 10 s file and pauses it at 0, so the position only moves by seeking.</summary>
    private async Task OpenPausedAsync(MainWindowViewModel viewModel)
    {
        var path = TestMedia.WriteToneWav(_folder, "ten-seconds.wav", 48000, 10 * 48000);
        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => viewModel.PlayerBar.IsPlaying, "playing");
        _player.Pause();
        UiWaitUntil(() => _player.Current.State == PlayerState.Paused && !viewModel.PlayerBar.IsPlaying, "paused");
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    /// <summary>The point at <paramref name="fraction"/> of the bar's width, on its vertical centre, in window coordinates.</summary>
    private static Point At(SeekBar bar, Window window, double fraction) =>
        bar.TranslatePoint(new Point(bar.Bounds.Width * fraction, Math.Floor(bar.Bounds.Height / 2)), window)!.Value;

    /// <summary>Renders a frame and reads the colour of one pixel (window coordinates, scaling 1).</summary>
    private static (byte R, byte G, byte B) PixelAt(Window window, Point point)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame()!;
        var pixels = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(new PixelRect((int)point.X, (int)point.Y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }
        return frame.Format == PixelFormat.Rgba8888 ? (pixels[0], pixels[1], pixels[2]) : (pixels[2], pixels[1], pixels[0]);
    }

    private static void AssertColour((byte R, byte G, byte B) expected, (byte R, byte G, byte B) actual, string where) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= 8 && Math.Abs(expected.G - actual.G) <= 8 && Math.Abs(expected.B - actual.B) <= 8,
            $"{where}: expected #{expected.R:X2}{expected.G:X2}{expected.B:X2}, got #{actual.R:X2}{actual.G:X2}{actual.B:X2}");

    [AvaloniaTheory]
    [InlineData(0.3)]
    [InlineData(0.85)]
    public async Task Clicking_at_x_percent_of_the_progress_bar_seeks_to_x_percent_and_the_bar_fills_to_there(double fraction)
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        await OpenPausedAsync(viewModel);
        var bar = Part<SeekBar>(window, "ProgressBar");
        AssertColour(Track, PixelAt(window, At(bar, window, 0.1)), "an empty bar at 10 %");

        var point = At(bar, window, fraction);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);

        UiWaitUntil(() => Math.Abs(_player.Current.Position.TotalSeconds - 10 * fraction) <= 0.5, $"the player is at {10 * fraction} s");
        UiWaitUntil(() => Math.Abs(viewModel.PlayerBar.Progress - fraction) < 0.01, "the bar follows the player");
        Assert.Equal(PlayerState.Paused, _player.Current.State);
        AssertColour(Fill, PixelAt(window, At(bar, window, fraction - 0.05)), "just before the click");
        AssertColour(Track, PixelAt(window, At(bar, window, fraction + 0.05)), "just after the click");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Dragging_along_the_progress_bar_seeks_only_on_release_to_the_release_point()
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        await OpenPausedAsync(viewModel);
        var bar = Part<SeekBar>(window, "ProgressBar");

        window.MouseDown(At(bar, window, 0.2), MouseButton.Left);
        window.MouseMove(At(bar, window, 0.5), RawInputModifiers.LeftMouseButton);
        window.MouseMove(At(bar, window, 0.7), RawInputModifiers.LeftMouseButton);
        // While dragging, the bar shows where the drag is, but nothing has seeked yet.
        AssertColour(Fill, PixelAt(window, At(bar, window, 0.65)), "under the drag");
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TimeSpan.Zero, _player.Current.Position);

        window.MouseUp(At(bar, window, 0.7), MouseButton.Left);

        UiWaitUntil(() => Math.Abs(_player.Current.Position.TotalSeconds - 7) <= 0.5, "the player is at 7 s");
        Assert.Equal(PlayerState.Paused, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Space_toggles_play_pause_even_when_a_button_has_focus()
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        await OpenPausedAsync(viewModel);
        Part<Button>(window, "StopButton").Focus();

        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "playing after Space");

        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        UiWaitUntil(() => _player.Current.State == PlayerState.Paused, "paused after Space");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Space_types_into_a_text_field_instead_of_toggling()
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        await OpenPausedAsync(viewModel);
        var box = new TextBox();
        Part<Panel>(window, "Frame").Children.Add(box);
        Dispatcher.UIThread.RunJobs();
        box.Focus();

        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyTextInput(" ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(PlayerState.Paused, _player.Current.State);
        Assert.Equal(" ", box.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void With_no_file_open_the_transport_buttons_and_the_progress_bar_are_disabled()
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        Dispatcher.UIThread.RunJobs();

        Assert.False(Part<Button>(window, "PlayPauseButton").IsEffectivelyEnabled);
        Assert.False(Part<Button>(window, "StopButton").IsEffectivelyEnabled);
        Assert.False(Part<SeekBar>(window, "ProgressBar").IsEffectivelyEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_stop_button_stops_at_the_start_and_the_time_shows_beside_the_file_name()
    {
        var (window, viewModel) = ShowWindow();
        using var _ = viewModel;
        await OpenPausedAsync(viewModel);
        viewModel.PlayerBar.SeekCommand.Execute(0.42);
        var time = Part<TextBlock>(window, "TimeText");
        UiWaitUntil(() => time.Text == "0:04 / 0:10", "the time text shows the seek");

        var stop = Part<Button>(window, "StopButton");
        var centre = stop.TranslatePoint(new Point(stop.Bounds.Width / 2, stop.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);

        UiWaitUntil(() => _player.Current.State == PlayerState.Stopped && time.Text == "0:00 / 0:10", "stopped at the start");
        window.Close();
    }
}
