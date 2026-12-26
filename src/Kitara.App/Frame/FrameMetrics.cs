using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Kitara.App.Frame;

/// <summary>
/// The frame's sizes, derived from the UI font's line height rather than fixed pixels,
/// so they follow each OS's UI font and a larger font size. At a 16 px line (Segoe UI
/// at 12 px, 96 DPI) the frame has a 29 px caption bar, a 36 px player bar and 20 px player
/// icons. Kitara's default font size is 12 px (9 pt), the Windows UI font size; the base font
/// Preferences change it.
/// </summary>
public sealed record FrameMetrics(double LineHeight)
{
    public const string CaptionHeightKey = "K.CaptionHeight";
    public const string PlayerBarHeightKey = "K.PlayerBarHeight";
    public const string IconSizeKey = "K.IconSize";
    public const string IconPaddingKey = "K.IconPadding";
    public const string PlayerBarPaddingKey = "K.PlayerBarPadding";
    public const string GapKey = "K.Gap";
    public const string DisplayPanelMarginKey = "K.DisplayPanelMargin";
    public const string DisplayPanelPaddingKey = "K.DisplayPanelPadding";
    public const string TimeTextMarginKey = "K.TimeTextMargin";
    public const string SeekBarHeightKey = "K.SeekBarHeight";
    public const string SmallIconSizeKey = "K.SmallIconSize";
    public const string MessagePaddingKey = "K.MessagePadding";
    public const string HeaderButtonMarginKey = "K.HeaderButtonMargin";
    public const string HeaderButtonPaddingKey = "K.HeaderButtonPadding";
    public const string HeaderButtonsInsetKey = "K.HeaderButtonsInset";
    public const string HeaderSeparatorMarginKey = "K.HeaderSeparatorMargin";
    public const string TitleButtonPaddingKey = "K.TitleButtonPadding";
    public const string TitleArrowMarginKey = "K.TitleArrowMargin";

    public const string PanelHeaderHeightKey = "K.PanelHeaderHeight";
    public const string PanelHeaderPaddingKey = "K.PanelHeaderPadding";

    /// <summary>The reference caption bar's 29 px at a 16 px line.</summary>
    public double CaptionHeight => Math.Round(LineHeight * 29 / 16);
    /// <summary>The reference player bar's 36 px at a 16 px line: two and a quarter lines.</summary>
    public double PlayerBarHeight => Math.Round(LineHeight * 9 / 4);
    /// <summary>
    /// A line and a quarter, snapped to whole multiples of the icons' 20 px design grid: Fluent's
    /// 1 px strokes only draw crisp at whole scales.
    /// </summary>
    public double IconSize => Math.Max(1, Math.Round(LineHeight * 5 / 4 / 20)) * 20;

    /// <summary>The small spacing unit: a quarter line (4 px at a 16 px line).</summary>
    public double Gap => Math.Max(1, Math.Round(LineHeight / 4));

    /// <summary>Measures one line of <paramref name="family"/> at <paramref name="fontSize"/>.</summary>
    public static FrameMetrics Measure(FontFamily family, double fontSize)
    {
        using var layout = new TextLayout("Ag", new Typeface(family), fontSize, null);
        return new FrameMetrics(layout.Height);
    }

    /// <summary>Publishes the sizes as resources the frame's views use through DynamicResource.</summary>
    public void ApplyTo(IResourceDictionary resources)
    {
        resources[CaptionHeightKey] = CaptionHeight;
        resources[PlayerBarHeightKey] = PlayerBarHeight;
        resources[IconSizeKey] = IconSize;
        resources[SmallIconSizeKey] = LineHeight;
        resources[MessagePaddingKey] = new Thickness(Gap * 2, 0, Gap, 0);
        resources[IconPaddingKey] = new Thickness(Gap);
        // Half a gap above and below: the transport buttons carry their own gap around the icon, and
        // a full gap would squeeze them out of the 36 px bar.
        resources[PlayerBarPaddingKey] = new Thickness(Gap, Gap / 2);
        resources[GapKey] = Gap;
        // The display panel sits between the transport buttons and the right edge, set in by six gaps.
        resources[DisplayPanelMarginKey] = new Thickness(Gap * 6, 0, Gap * 6, 0);
        resources[DisplayPanelPaddingKey] = new Thickness(Gap * 2, 0, Gap * 2, 0);
        resources[TimeTextMarginKey] = new Thickness(Gap * 2, 0, 0, 0);
        // The slim progress bar's hit area: a gap above and below its 2 px track, plus one.
        resources[SeekBarHeightKey] = Gap * 2 + 1;
        // Header-bar buttons sit a gap in from the bar's top and bottom, half a gap apart, with two
        // gaps either side of their caption; a separator is a line a gap and a half shorter at each end.
        resources[HeaderButtonMarginKey] = new Thickness(Gap / 2, Gap);
        resources[HeaderButtonPaddingKey] = new Thickness(Gap * 2, 0);
        // Without a menu button, the first button starts where the menu button's bars do: its padding,
        // then 5 units into the 20-unit icon grid; less the button's own margin.
        resources[HeaderButtonsInsetKey] = new Thickness(Gap + IconSize * 5 / 20 - Gap / 2, 0, 0, 0);
        resources[HeaderSeparatorMarginKey] = new Thickness(Gap, Gap * 3 / 2);
        // A panel's header is as high as the track list's beside it.
        resources[PanelHeaderHeightKey] = Math.Round(LineHeight * 13 / 8);
        resources[PanelHeaderPaddingKey] = new Thickness(Gap * 2, 0);
        // The Title button's text starts four gaps after the Menu button, as the reference's name
        // starts about 43 px from the window's edge after its 28 px menu button; two gaps end it.
        resources[TitleButtonPaddingKey] = new Thickness(Gap * 4, 0, Gap * 2, 0);
        resources[TitleArrowMarginKey] = new Thickness(Gap / 2, 0, 0, 0);
    }
}
