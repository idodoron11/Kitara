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
    public void With_no_file_open_the_transport_commands_are_disabled_and_the_time_is_blank()
    {
        using var viewModel = new MainWindowViewModel(_player);
        var bar = viewModel.PlayerBar;

        Assert.False(bar.PlayPauseCommand.CanExecute(null));
        Assert.False(bar.StopCommand.CanExecute(null));
        Assert.False(bar.SeekCommand.CanExecute(0.5));
        Assert.Equal("", bar.ElapsedText);
        Assert.Equal("", bar.TotalText);
        Assert.Equal(0, bar.Progress);
    }

    [AvaloniaFact]
    public async Task The_player_bar_shows_elapsed_and_total_time_and_progress()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 75 * 48000 / 10); // 7.5 s
        using var viewModel = new MainWindowViewModel(_player);
        var bar = viewModel.PlayerBar;
        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => bar.IsPlaying, "playing");

        Assert.Equal("0:00", bar.ElapsedText);
        Assert.Equal("0:07", bar.TotalText);
        Assert.True(bar.StopCommand.CanExecute(null));
        Assert.True(bar.SeekCommand.CanExecute(0.5));

        bar.SeekCommand.Execute(0.4); // 3 s
        UiWaitUntil(() => bar.ElapsedText == "0:03", "the elapsed time follows the seek");
        Assert.Equal(0.4, bar.Progress, 3);
        Assert.Equal(TimeSpan.FromSeconds(3), _player.Current.Position);
    }

    [AvaloniaFact]
    public async Task The_stop_command_stops_at_the_start_and_play_then_starts_from_there()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var viewModel = new MainWindowViewModel(_player);
        var bar = viewModel.PlayerBar;
        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => bar.IsPlaying, "playing");
        bar.SeekCommand.Execute(0.5);
        UiWaitUntil(() => bar.ElapsedText == "0:02", "seeked");

        bar.StopCommand.Execute(null);

        UiWaitUntil(() => _player.Current.State == PlayerState.Stopped && bar.ElapsedText == "0:00", "stopped at the start");
        Assert.False(bar.IsPlaying);
        Assert.Equal(0, bar.Progress);
        Assert.Equal("0:05", bar.TotalText);
        Assert.True(bar.PlayPauseCommand.CanExecute(null)); // the file stays open: play starts it again
        bar.PlayPauseCommand.Execute(null);
        UiWaitUntil(() => bar.IsPlaying, "playing again");
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59.9, "0:59")]
    [InlineData(61, "1:01")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(4000.5, "1:06:40")]
    public void Times_show_as_minutes_and_seconds_with_hours_from_one_hour(double seconds, string expected) =>
        Assert.Equal(expected, PlayerBarViewModel.FormatTime(TimeSpan.FromSeconds(seconds)));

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
