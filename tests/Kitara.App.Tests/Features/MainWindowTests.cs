using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
}
