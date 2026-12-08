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

/// <summary>The window's non-modal error message, with real Playback and Audio over capture output.</summary>
public sealed class MessageBarTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;

    public MessageBarTests()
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
    public async Task A_damaged_file_shows_a_message_naming_the_problem_until_it_is_dismissed()
    {
        var path = BadMedia.TruncatedDamagedFlac(_folder, "Broken Song.flac");
        using var viewModel = new MainWindowViewModel(_player);
        Assert.False(viewModel.Message.IsVisible);

        await viewModel.OpenCommand.ExecuteAsync(path);

        UiWaitUntil(() => viewModel.Message.IsVisible, "the message shows");
        Assert.Equal("Can't play \u201cBroken Song.flac\u201d: the file is damaged.", viewModel.Message.Text);
        Assert.Equal(PlayerState.Stopped, _player.Current.State);
        Assert.False(viewModel.PlayerBar.PlayPauseCommand.CanExecute(null));

        viewModel.Message.DismissCommand.Execute(null);
        Assert.False(viewModel.Message.IsVisible);
        Assert.False(viewModel.Message.DismissCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_file_that_plays_after_a_failure_clears_the_message()
    {
        using var viewModel = new MainWindowViewModel(_player);
        await viewModel.OpenCommand.ExecuteAsync(Path.Combine(_folder, "missing.flac"));
        UiWaitUntil(() => viewModel.Message.IsVisible, "the message shows");
        Assert.Contains("could not be read", viewModel.Message.Text);

        await viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000));

        UiWaitUntil(() => !viewModel.Message.IsVisible, "the message is cleared");
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [AvaloniaFact]
    public async Task No_output_device_tells_the_owner_to_check_it()
    {
        using var output = new NoDeviceOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var viewModel = new MainWindowViewModel(player);

        await viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800));

        UiWaitUntil(() => viewModel.Message.IsVisible, "the message shows");
        Assert.Equal("No output device could be opened. Check your output device.", viewModel.Message.Text);
    }

    [AvaloniaFact]
    public async Task The_window_shows_the_protected_file_message_and_its_button_dismisses_it()
    {
        var path = BadMedia.ProtectedM4p(_folder, "Bought Song.m4p");
        using var viewModel = new MainWindowViewModel(_player);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MessageBar");
        Assert.False(bar.IsEffectivelyVisible);

        await viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => bar.IsEffectivelyVisible, "the message bar shows");

        var text = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "MessageText");
        Assert.Equal("Can't play \u201cBought Song.m4p\u201d: the file is copy-protected (DRM).", text.Text);
        Assert.True(text.Bounds.Width > 0 && text.Bounds.Height > 0);

        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DismissMessageButton");
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);

        UiWaitUntil(() => !bar.IsEffectivelyVisible, "the message bar is dismissed");
        Assert.Equal(PlayerState.Stopped, _player.Current.State);
        window.Close();
    }
}
