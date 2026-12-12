using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Kitara.App.Tests;

/// <summary>A headless window's rendered frame as colours, for pixel checks (window coordinates at scaling 1).</summary>
internal sealed class RenderedFrame
{
    private readonly byte[] rgba;

    private RenderedFrame(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        this.rgba = rgba;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Renders <paramref name="window"/> now and reads every pixel.</summary>
    public static RenderedFrame Capture(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame()!;
        var size = frame.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        if (frame.Format != PixelFormat.Rgba8888)
        {
            for (var i = 0; i < bytes.Length; i += 4) (bytes[i], bytes[i + 2]) = (bytes[i + 2], bytes[i]);
        }

        return new RenderedFrame(size.Width, size.Height, bytes);
    }

    public Color this[int x, int y]
    {
        get
        {
            var i = ((y * Width) + x) * 4;
            return Color.FromRgb(rgba[i], rgba[i + 1], rgba[i + 2]);
        }
    }

    public Color At(Point point) => this[(int)point.X, (int)point.Y];

    /// <summary>The pixels in <paramref name="rect"/> (whole pixels inside it) that match <paramref name="match"/>.</summary>
    public IEnumerable<(int X, int Y)> Where(Rect rect, Func<Color, bool> match)
    {
        for (var y = (int)Math.Ceiling(rect.Top); y < (int)Math.Floor(rect.Bottom); y++)
        {
            for (var x = (int)Math.Ceiling(rect.Left); x < (int)Math.Floor(rect.Right); x++)
            {
                if (match(this[x, y])) yield return (x, y);
            }
        }
    }

    /// <summary>Whether <paramref name="actual"/> is within <paramref name="tolerance"/> of <paramref name="expected"/> in every channel.</summary>
    public static bool Near(Color expected, Color actual, int tolerance = 8) =>
        Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance;
}
