using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The window's non-modal error message, with real Playback and Audio over capture output.</summary>
public sealed class MessageBarTests : MainWindowTestBase
{
    [AvaloniaFact]
    public async Task A_damaged_file_shows_a_message_naming_the_problem_until_it_is_dismissed()
    {
        var path = BadMedia.TruncatedDamagedFlac(_folder, "Broken Song.flac");
        Assert.False(_viewModel.Message.IsVisible);

        await _viewModel.OpenCommand.ExecuteAsync(path);

        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows");
        Assert.Equal("Can't play \u201cBroken Song.flac\u201d: the file is damaged.", _viewModel.Message.Text);
        Assert.Equal(PlayerState.Stopped, _player.Current.State);

        _viewModel.Message.DismissCommand.Execute(null);
        Assert.False(_viewModel.Message.IsVisible);
        Assert.False(_viewModel.Message.DismissCommand.CanExecute(null));

        _viewModel.PlayerBar.PlayPauseCommand.Execute(null); // tries again
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows again");
    }

    [AvaloniaFact]
    public async Task A_file_that_plays_after_a_failure_clears_the_message()
    {
        await _viewModel.OpenCommand.ExecuteAsync(Path.Combine(_folder, "missing.flac"));
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows");
        Assert.Contains("could not be read", _viewModel.Message.Text);

        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000));

        UiWaitUntil(() => !_viewModel.Message.IsVisible, "the message is cleared");
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [AvaloniaFact]
    public async Task No_output_device_tells_the_owner_to_check_it()
    {
        using var output = new NoDeviceOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);
        using var viewModel = new MainWindowViewModel(nowPlaying, _library, _settings, _presets);

        await viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800));

        UiWaitUntil(() => viewModel.Message.IsVisible, "the message shows");
        Assert.Equal("No output device could be opened. Check your output device.", viewModel.Message.Text);
    }

    [AvaloniaFact]
    public async Task The_window_shows_the_protected_file_message_and_its_button_dismisses_it()
    {
        var path = BadMedia.ProtectedM4p(_folder, "Bought Song.m4p");
        var window = ShowWindow();
        var bar = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MessageBar");
        Assert.False(bar.IsEffectivelyVisible);

        await _viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => bar.IsEffectivelyVisible, "the message bar shows");

        var text = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "MessageText");
        Assert.Equal("Can't play \u201cBought Song.m4p\u201d: the file is copy-protected (DRM).", text.Text);
        UiWaitUntil(() => text.Bounds.Width > 0 && text.Bounds.Height > 0, "the text is laid out"); // visible comes before that

        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DismissMessageButton");
        Click(window, button);

        UiWaitUntil(() => !bar.IsEffectivelyVisible, "the message bar is dismissed");
        Assert.Equal(PlayerState.Stopped, _player.Current.State);
        window.Close();
    }
}
