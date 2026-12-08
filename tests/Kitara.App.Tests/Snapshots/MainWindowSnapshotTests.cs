using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Snapshots;

/// <summary>
/// Headless snapshots of the main window at 1280x800 (bundled Inter font), against Kitara's own
/// committed baselines, one set per OS (the caption row is Windows-only). A mismatch or a missing
/// baseline writes the rendered image to <c>snapshots-actual/</c> in the test output folder, which CI
/// uploads when the tests fail; to accept it, copy it over the baseline in this folder.
/// </summary>
public sealed class MainWindowSnapshotTests : IDisposable
{
    /// <summary>The largest difference allowed in any colour channel of any pixel.</summary>
    private const int ChannelTolerance = 16;

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly MainWindowViewModel _viewModel;

    public MainWindowSnapshotTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _viewModel = new MainWindowViewModel(_player);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static string OsName => LogFolder.CurrentOs() switch
    {
        HostOs.Windows => "windows",
        HostOs.MacOS => "macos",
        _ => "linux",
    };

    private static string BaselineFolder([CallerFilePath] string thisFile = "") => Path.GetDirectoryName(thisFile)!;

    private MainWindow ShowWindow()
    {
        var window = new MainWindow { DataContext = _viewModel, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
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
    public void The_empty_main_window_matches_its_baseline()
    {
        var window = ShowWindow();
        AssertMatchesBaseline(window, "main-window-empty");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_main_window_with_a_file_playing_matches_its_baseline()
    {
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 10 * 48000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        // The capture output consumes nothing unless drained, so the position stays where the seek puts it.
        _viewModel.PlayerBar.SeekCommand.Execute(0.4);
        var time = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TimeText");
        UiWaitUntil(() => time.Text == "0:04 / 0:10", "the time shows 0:04");

        AssertMatchesBaseline(window, "main-window-playing");
        window.Close();
    }

    private static void AssertMatchesBaseline(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame()!;
        var fileName = $"{name}.{OsName}.png";
        var baselinePath = Path.Combine(BaselineFolder(), fileName);

        string? problem = null;
        if (!File.Exists(baselinePath))
        {
            problem = $"there is no baseline {fileName}";
        }
        else
        {
            using var baseline = new Bitmap(baselinePath);
            problem = Compare(ReadPixels(frame), ReadPixels(baseline));
        }

        if (problem is null) return;
        var actualFolder = Path.Combine(AppContext.BaseDirectory, "snapshots-actual");
        Directory.CreateDirectory(actualFolder);
        var actualPath = Path.Combine(actualFolder, fileName);
        frame.Save(actualPath, PngBitmapEncoderOptions.Default);
        Assert.Fail($"{name}: {problem}. The rendered image is at {actualPath}; if it is right, copy it over {baselinePath}.");
    }

    private sealed record Pixels(int Width, int Height, byte[] Rgba);

    private static Pixels ReadPixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }
        if (bitmap.Format != PixelFormat.Rgba8888)
        {
            for (var i = 0; i < bytes.Length; i += 4) (bytes[i], bytes[i + 2]) = (bytes[i + 2], bytes[i]);
        }
        return new Pixels(size.Width, size.Height, bytes);
    }

    private static string? Compare(Pixels actual, Pixels baseline)
    {
        if (actual.Width != baseline.Width || actual.Height != baseline.Height)
        {
            return $"the size is {actual.Width}x{actual.Height}, the baseline's {baseline.Width}x{baseline.Height}";
        }
        var different = 0;
        (int X, int Y)? first = null;
        for (var i = 0; i < actual.Rgba.Length; i += 4)
        {
            var differs = false;
            for (var c = 0; c < 3; c++) differs |= Math.Abs(actual.Rgba[i + c] - baseline.Rgba[i + c]) > ChannelTolerance;
            if (!differs) continue;
            different++;
            first ??= (i / 4 % actual.Width, i / 4 / actual.Width);
        }
        return different == 0 ? null : $"{different} pixels differ by more than {ChannelTolerance} in a channel, the first at {first}";
    }
}
