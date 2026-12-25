using Avalonia;
using Kitara.App.Frame;

namespace Kitara.App.Tests.Frame;

/// <summary>A screen list the test sets: monitors can be added and removed between starts.</summary>
internal sealed class FakeScreens(params ScreenArea[] screens) : IScreenList
{
    public List<ScreenArea> Screens { get; } = [.. screens];

    public IReadOnlyList<ScreenArea> All => Screens;

    /// <summary>A screen with a taskbar of <paramref name="taskbar"/> pixels at its bottom.</summary>
    public static ScreenArea Screen(int x, int y, int width, int height, double scaling = 1, bool primary = false, int taskbar = 40) =>
        new(new PixelRect(x, y, width, height), new PixelRect(x, y, width, height - taskbar), scaling, primary);
}
