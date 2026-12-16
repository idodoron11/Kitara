using Avalonia;
using Avalonia.Controls;

namespace Kitara.App.Frame;

/// <summary>One screen: its bounds and working area (the part not taken by taskbars and docks) in screen pixels, its scaling, and whether it is the primary screen.</summary>
public sealed record ScreenArea(PixelRect Bounds, PixelRect WorkingArea, double Scaling, bool IsPrimary);

/// <summary>The screens connected now, which a window's remembered place is checked against.</summary>
public interface IScreenList
{
    IReadOnlyList<ScreenArea> All { get; }
}

/// <summary>The screens as the windowing platform reports them to <paramref name="window"/>; none when it reports none.</summary>
internal sealed class PlatformScreenList(TopLevel window) : IScreenList
{
    public IReadOnlyList<ScreenArea> All =>
        window.Screens?.All.Select(s => new ScreenArea(s.Bounds, s.WorkingArea, s.Scaling, s.IsPrimary)).ToList() ?? [];
}
