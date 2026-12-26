using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.Library;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// A <b>Scan</b> seen in the main window, headless: "Scanning n of m" with Cancel in the message
/// bar, the summary at the end, and the track list filling in batches while the scan runs. The
/// Library is real; its tag reader is the real one behind a gate, so a test can hold the scan at a
/// chosen file.
/// </summary>
public sealed class ScanMessageTests : PlaybackTestBase
{
    private readonly string _music;
    private readonly GatedTagReader _reader = new(new TagReader());
    private readonly SqliteLibrary _gatedLibrary;
    private readonly MainWindowViewModel _viewModel;

    public ScanMessageTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        _gatedLibrary = SqliteLibrary.Open(Path.Combine(_folder, "gated-library"), _reader, NullLogger<SqliteLibrary>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _gatedLibrary);
    }

    public override void Dispose()
    {
        _reader.Release();
        _viewModel.Dispose();
        _gatedLibrary.Dispose();
        base.Dispose();
    }

    [AvaloniaFact]
    public void The_message_bar_shows_scanning_n_of_m_with_cancel_then_the_summary()
    {
        Track("a.mp3");
        Track("b.mp3");
        Track("c.mp3");
        File.WriteAllBytes(Path.Combine(_music, "broken.mp3"), new byte[40 * 1024]);
        _reader.BlockAt = 1;
        var window = ShowWindow();

        var scan = _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        var text = Part<TextBlock>(window, "MessageText");
        var cancel = Part<Button>(window, "CancelScanButton");
        UiWaitUntil(() => text.Text == "Scanning 0 of 4" && text.IsEffectivelyVisible, "the progress shows");
        Assert.True(cancel.IsEffectivelyVisible);

        _reader.Release();
        UiWaitUntil(() => scan.IsCompleted, "the scan ends");
        UiWaitUntil(() => text.Text == "3 tracks added, 1 file could not be read", "the summary shows");
        Assert.True(text.IsEffectivelyVisible);
        Assert.False(cancel.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_summary_with_no_unreadable_files_names_only_the_tracks_added()
    {
        Track("a.mp3");
        var window = ShowWindow();

        var scan = _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        UiWaitUntil(() => scan.IsCompleted, "the scan ends");
        var text = Part<TextBlock>(window, "MessageText");
        UiWaitUntil(() => text.Text == "1 track added", "the summary shows");
        window.Close();
    }

    [AvaloniaFact]
    public void The_track_list_shows_tracks_before_the_scan_ends()
    {
        Tracks(150);
        _reader.BlockAt = 130;
        var window = ShowWindow();
        var list = Part<TrackListView>(window, "TrackList");

        var scan = _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        var text = Part<TextBlock>(window, "MessageText");
        UiWaitUntil(() => text.Text == "Scanning 129 of 150", "the scan is held at file 130");
        UiWaitUntil(() => list.Rows?.Count == 100, "the first batch is listed");
        Assert.False(scan.IsCompleted);

        _reader.Release();
        UiWaitUntil(() => list.Rows?.Count == 150, "every track is listed");
        window.Close();
    }

    [AvaloniaFact]
    public void Cancel_stops_the_scan_without_asking_and_keeps_the_tracks_written()
    {
        Tracks(150);
        _reader.BlockAt = 120;
        var window = ShowWindow();
        var list = Part<TrackListView>(window, "TrackList");
        var text = Part<TextBlock>(window, "MessageText");
        var scan = _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });
        UiWaitUntil(() => text.Text == "Scanning 119 of 150", "the scan is held at file 120");

        Click(window, Part<Button>(window, "CancelScanButton"));
        _reader.Release();

        UiWaitUntil(() => scan.IsCompleted, "the scan stops");
        UiWaitUntil(() => text.Text == "Scan cancelled: 120 tracks added", "the summary shows");
        UiWaitUntil(() => list.Rows?.Count == 120, "the tracks written are listed");
        Assert.Equal(120, _reader.Reads);
        window.Close();
    }

    [AvaloniaFact]
    public void A_playback_error_during_a_scan_stays_until_dismissed_then_the_progress_returns()
    {
        Tracks(150);
        _reader.BlockAt = 50;
        var window = ShowWindow();
        var text = Part<TextBlock>(window, "MessageText");
        var scan = _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });
        UiWaitUntil(() => text.Text == "Scanning 49 of 150", "the scan is held");

        _ = _viewModel.OpenCommand.ExecuteAsync(Path.Combine(_folder, "missing.flac"));
        UiWaitUntil(() => text.Text?.Contains("could not be read", StringComparison.Ordinal) == true, "the error shows");
        Assert.False(Part<Button>(window, "CancelScanButton").IsEffectivelyVisible);

        _viewModel.Message.DismissCommand.Execute(null);
        _reader.Release();
        UiWaitUntil(() => scan.IsCompleted, "the scan ends");
        UiWaitUntil(() => text.Text == "150 tracks added", "the summary shows");
        window.Close();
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

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
    }

    private string Track(string name) => TaggedMedia.Mp3(_music, name, new TestTags(Title: name, Artist: "Artist"));

    private void Tracks(int count)
    {
        var first = Track("000.mp3");
        for (var i = 1; i < count; i++) File.Copy(first, Path.Combine(_music, $"{i:000}.mp3"));
    }

    /// <summary>The real tag reader, holding the scanning thread at read number <see cref="BlockAt"/> until released.</summary>
    private sealed class GatedTagReader(ITagReader inner) : ITagReader
    {
        private readonly ManualResetEventSlim _released = new();
        private int _reads;

        public int BlockAt { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        public void Release() => _released.Set();

        public TagReadResult Read(string path)
        {
            if (Interlocked.Increment(ref _reads) == BlockAt) _released.Wait(TimeSpan.FromSeconds(20));
            return inner.Read(path);
        }
    }
}
