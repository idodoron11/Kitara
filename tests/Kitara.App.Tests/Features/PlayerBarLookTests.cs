using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The player bar's look: icons coloured by tokens, sizes from the UI font.</summary>
public sealed class PlayerBarLookTests : PlaybackTestBase
{
    private readonly MainWindowViewModel _viewModel;

    public PlayerBarLookTests()
    {
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        base.Dispose();
    }

    private MainWindow ShowWindow()
    {
        var window = new MainWindow { DataContext = _viewModel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    /// <summary>The darkest pixel inside <paramref name="control"/>: on an outline icon, a fully covered stroke pixel.</summary>
    private static (byte R, byte G, byte B) DarkestPixel(Window window, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame()!;
        var origin = control.TranslatePoint(default, window)!.Value;
        var rect = new PixelRect((int)origin.X, (int)origin.Y, (int)control.Bounds.Width, (int)control.Bounds.Height);
        var pixels = new byte[rect.Width * rect.Height * 4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(rect, handle.AddrOfPinnedObject(), pixels.Length, rect.Width * 4);
        }
        finally
        {
            handle.Free();
        }
        var rgba = frame.Format == PixelFormat.Rgba8888;
        (byte R, byte G, byte B) darkest = (255, 255, 255);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var pixel = rgba ? (pixels[i], pixels[i + 1], pixels[i + 2]) : (pixels[i + 2], pixels[i + 1], pixels[i]);
            if (pixel.Item1 + pixel.Item2 + pixel.Item3 < darkest.R + darkest.G + darkest.B) darkest = pixel;
        }
        return darkest;
    }

    private static void AssertColour(string expected, (byte R, byte G, byte B) actual, string what)
    {
        var colour = Color.Parse(expected);
        Assert.True(Math.Abs(colour.R - actual.R) <= 8 && Math.Abs(colour.G - actual.G) <= 8 && Math.Abs(colour.B - actual.B) <= 8,
            $"{what}: expected {expected}, got #{actual.R:X2}{actual.G:X2}{actual.B:X2}");
    }

    [AvaloniaFact]
    public async Task The_transport_icons_take_the_disabled_control_colour_without_a_file_and_the_default_colour_with_one()
    {
        var window = ShowWindow();
        AssertColour("#787878", DarkestPixel(window, Part<Icon>(window, "PlayIcon")), "play, no file (PlayerFlat.Control.Disabled)");
        AssertColour("#787878", DarkestPixel(window, Part<Icon>(window, "StopIcon")), "stop, no file");
        AssertColour("#787878", DarkestPixel(window, Part<Icon>(window, "PreviousIcon")), "previous, no file");
        AssertColour("#787878", DarkestPixel(window, Part<Icon>(window, "NextIcon")), "next, no file");

        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 48000));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!_viewModel.PlayerBar.IsPlaying)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting until playing");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        AssertColour("#282828", DarkestPixel(window, Part<Icon>(window, "PauseIcon")), "pause, playing (PlayerFlat.Control.Default)");
        AssertColour("#282828", DarkestPixel(window, Part<Icon>(window, "StopIcon")), "stop, playing");
        AssertColour("#282828", DarkestPixel(window, Part<Icon>(window, "PreviousIcon")), "previous, playing");
        AssertColour("#282828", DarkestPixel(window, Part<Icon>(window, "NextIcon")), "next, playing");
        window.Close();
    }

    [AvaloniaFact]
    public void The_player_bar_and_its_icons_grow_with_the_font_size()
    {
        var window = ShowWindow();
        var bar = Part<Border>(window, "PlayerBar");
        var icon = Part<Icon>(window, "StopIcon");
        var (barAt12, iconAt12) = (bar.Bounds.Height, icon.Bounds.Width);

        window.FontSize = 24;
        Dispatcher.UIThread.RunJobs();

        Assert.InRange(bar.Bounds.Height / barAt12, 1.8, 2.2);
        Assert.InRange(icon.Bounds.Width / iconAt12, 1.8, 2.2);
        window.Close();
    }

    [AvaloniaFact]
    public void The_transport_buttons_fit_the_player_bar_unsqueezed()
    {
        var window = ShowWindow();

        // A 20 px icon with a 4 px gap above and below it.
        string[] buttons = ["PreviousButton", "PlayPauseButton", "NextButton", "StopButton", "RepeatButton", "ShuffleButton"];
        Assert.All(buttons, name => Assert.Equal(28, Part<Button>(window, name).Bounds.Height));
        // Previous, play/pause and next stand together, in that order; stop follows, and repeat and shuffle are at the far end.
        Assert.Equal(buttons, buttons.OrderBy(name => Part<Button>(window, name).Bounds.X));
        window.Close();
    }

    [AvaloniaFact]
    public void Kitara_sets_no_font_so_text_uses_the_OS_UI_font()
    {
        var window = ShowWindow();

        Assert.Equal(FontFamily.Default, window.FontFamily);
        Assert.Equal(FontFamily.Default, Part<TextBlock>(window, "DisplayNameText").FontFamily);
        window.Close();
    }
}
