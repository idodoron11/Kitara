using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Features.PlayerBar;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The main window's and player bar's view models, with real Playback and Audio over capture output.</summary>
public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;

    public MainWindowViewModelTests()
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

    /// <summary>Runs the UI thread's queued work until <paramref name="condition"/> holds.</summary>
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
    public async Task The_open_command_with_a_path_starts_playback_and_the_player_bar_shows_the_file_name()
    {
        var path = TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 96_000);
        using var viewModel = new MainWindowViewModel(_player);
        Assert.False(viewModel.PlayerBar.IsPlaying);
        Assert.False(viewModel.PlayerBar.PlayPauseCommand.CanExecute(null));

        await viewModel.OpenCommand.ExecuteAsync(path);

        UiWaitUntil(() => viewModel.PlayerBar.IsPlaying, "the player bar shows playing");
        Assert.Equal("Some Song.wav", viewModel.PlayerBar.FileName);
        Assert.True(viewModel.PlayerBar.PlayPauseCommand.CanExecute(null));
        Assert.Equal(PlayerState.Playing, _player.Current.State);
        Assert.True(_capture.Drain(new float[4800 * 2]) > 0, "the output receives the file's frames");
    }

    [AvaloniaFact]
    public async Task The_play_pause_command_toggles_between_paused_and_playing()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        using var viewModel = new MainWindowViewModel(_player);
        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => viewModel.PlayerBar.IsPlaying, "playing");

        viewModel.PlayerBar.PlayPauseCommand.Execute(null);
        UiWaitUntil(() => !viewModel.PlayerBar.IsPlaying, "paused");
        Assert.Equal(PlayerState.Paused, _player.Current.State);

        viewModel.PlayerBar.PlayPauseCommand.Execute(null);
        UiWaitUntil(() => viewModel.PlayerBar.IsPlaying, "playing again");
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [AvaloniaFact]
    public void Disposing_the_view_model_ends_its_subscription_to_playback()
    {
        var viewModel = new MainWindowViewModel(_player);
        var changes = 0;
        viewModel.PlayerBar.PropertyChanged += (_, _) => changes++;
        viewModel.Dispose();

        _player.OpenAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800)).Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(50);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, changes);
    }
}
