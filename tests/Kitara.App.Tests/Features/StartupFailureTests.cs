using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Startup;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// What Kitara shows when its <b>Library</b> cannot be opened at start, headless, with the open
/// errors coming from a real Library: the message window and the exit it asks for.
/// </summary>
public sealed class StartupFailureTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly List<int> _exits = [];

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public void A_library_in_use_shows_kitara_is_already_running_and_ok_asks_to_exit()
    {
        var libraryFolder = Path.Combine(_folder, "library");
        using var running = Open(libraryFolder);
        var error = Assert.Throws<LibraryOpenException>(() => Open(libraryFolder));

        var window = Show(error);

        Assert.Equal("Kitara is already running", Part<TextBlock>(window, "StartupMessageText").Text);
        Assert.Empty(_exits);
        Click(window, Part<Button>(window, "StartupOkButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible, "the window closes");
        Assert.Equal([StartupFailure.ExitCode], _exits);
    }

    [AvaloniaFact]
    public void Another_open_error_shows_its_own_message()
    {
        var notAFolder = Path.Combine(_folder, "a-file");
        File.WriteAllText(notAFolder, "");
        var error = Assert.Throws<LibraryOpenException>(() => Open(Path.Combine(notAFolder, "library")));

        var window = Show(error);

        Assert.Equal(error.Message, Part<TextBlock>(window, "StartupMessageText").Text);
        Assert.Contains(Path.Combine(notAFolder, "library"), error.Message, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Closing_the_window_asks_to_exit_once()
    {
        var notAFolder = Path.Combine(_folder, "a-file");
        File.WriteAllText(notAFolder, "");
        var window = Show(Assert.Throws<LibraryOpenException>(() => Open(Path.Combine(notAFolder, "library"))));

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([StartupFailure.ExitCode], _exits);
    }

    private static SqliteLibrary Open(string folder) =>
        SqliteLibrary.Open(folder, new TagReader(), NullLogger<SqliteLibrary>.Instance);

    private Window Show(LibraryOpenException error)
    {
        var window = StartupFailure.CreateWindow(error, _exits.Add);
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
}
