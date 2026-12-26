using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Startup;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The question before Kitara closes while an <b>Entry</b> plays. The window closes for each reason
/// the desktop lifetime and the OS close it with; the lifetime itself, which would end the tests'
/// UI thread, is stood in for.
/// </summary>
public sealed class CloseConfirmationTests : PlaybackTestBase
{
    private readonly MainWindowViewModel _viewModel;
    private readonly SettingsStore _settings;
    private readonly LifetimeStandIn _exit = new();

    public CloseConfirmationTests()
    {
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
    }

    public override void Dispose()
    {
        _exit.Window?.Close(); // nothing plays any more, or the test failed
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    /// <summary>Closes the window as the desktop lifetime does for an exit or a restart.</summary>
    private sealed class LifetimeStandIn : IApplicationExit
    {
        public MainWindow? Window { get; set; }

        public bool IsRestarting { get; private set; }

        public void Exit() => CloseCore(Window!, WindowCloseReason.ApplicationShutdown, isProgrammatic: true, ignoreCancel: false);

        public void Restart()
        {
            IsRestarting = true;
            Exit();
        }
    }

    // How Avalonia's lifetime closes a window, with its reason; there is no public way to give one.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CloseCore")]
    private static extern void CloseCore(Window window, WindowCloseReason reason, bool isProgrammatic, bool ignoreCancel);

    /// <summary>A main window that asks before closing, with a file playing.</summary>
    private async Task<MainWindow> ShowPlayingAsync(HostOs? os = null, bool ask = true)
    {
        _settings.Set(StartAndCloseSettings.ConfirmCloseWhilePlaying, ask);
        var window = new MainWindow { HostOs = os ?? Host.Os, DataContext = _viewModel, ApplicationExit = _exit, Settings = _settings };
        _exit.Window = window;
        window.Show();
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 10 * 48000));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        return window;
    }

    private static MessageDialog? Question(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault();
    }

    private static void Answer(Window window, string button)
    {
        Question(window)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RunAsync(MainWindow window, string command)
    {
        await window.Commands.RunAsync(command);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Closing_the_window_while_a_track_plays_asks_and_no_keeps_it_open()
    {
        var window = await ShowPlayingAsync();

        window.Close();
        Assert.Equal("Close Kitara?", Question(window)?.Text);
        Assert.True(window.IsVisible);
        Answer(window, "NoButton");
        Assert.True(window.IsVisible);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);

        window.Close(); // asks again
        Answer(window, "YesButton");
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Exit_while_a_track_plays_asks_once_and_yes_exits()
    {
        var window = await ShowPlayingAsync();

        await RunAsync(window, "GeneralExitApplication");
        await RunAsync(window, "GeneralExitApplication");
        Assert.NotNull(Question(window)); // the only one
        Assert.True(window.IsVisible);

        Answer(window, "YesButton");
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Closing_does_not_ask_by_default()
    {
        Assert.False(StartAndCloseSettings.ConfirmCloseWhilePlaying.Default);
        var window = await ShowPlayingAsync(ask: false);

        window.Close();

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Closing_while_paused_or_stopped_does_not_ask()
    {
        var window = await ShowPlayingAsync();
        _nowPlaying.Pause();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "paused");

        window.Close();

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_restart_does_not_ask()
    {
        var window = await ShowPlayingAsync();

        await RunAsync(window, "GeneralRestart");

        Assert.False(window.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows, WindowCloseReason.OSShutdown)]
    [InlineData(HostOs.MacOS, WindowCloseReason.OSShutdown)]
    [InlineData(HostOs.Linux, WindowCloseReason.OSShutdown)]
    [InlineData(HostOs.Windows, WindowCloseReason.ApplicationShutdown)] // signing out of Windows
    public async Task The_end_of_the_os_session_is_never_held_up(HostOs os, WindowCloseReason reason)
    {
        var window = await ShowPlayingAsync(os);

        CloseCore(window, reason, isProgrammatic: false, ignoreCancel: false);

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_end_of_the_os_session_closes_kitara_while_the_question_is_open()
    {
        var window = await ShowPlayingAsync();
        window.Close();
        Assert.NotNull(Question(window));

        CloseCore(window, WindowCloseReason.OSShutdown, isProgrammatic: false, ignoreCancel: false);
        Dispatcher.UIThread.RunJobs();

        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Quit_from_the_macos_dock_asks()
    {
        var window = await ShowPlayingAsync(HostOs.MacOS);

        CloseCore(window, WindowCloseReason.ApplicationShutdown, isProgrammatic: false, ignoreCancel: false);

        Assert.NotNull(Question(window));
        Answer(window, "YesButton");
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_minimised_window_comes_back_to_ask()
    {
        var window = await ShowPlayingAsync();
        window.WindowState = WindowState.Maximized;
        window.WindowState = WindowState.Minimized;

        window.Close();

        Assert.NotNull(Question(window));
        Assert.Equal(WindowState.Maximized, window.WindowState);
        Answer(window, "YesButton");
    }
}
