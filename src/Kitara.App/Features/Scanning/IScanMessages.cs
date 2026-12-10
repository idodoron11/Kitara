namespace Kitara.App.Features.Scanning;

/// <summary>Where the scanner shows a <b>Scan</b>'s progress and summary (the message bar).</summary>
public interface IScanMessages
{
    /// <summary>Shows a running Scan's progress with a Cancel button that calls <paramref name="cancel"/>.</summary>
    void ShowProgress(string text, Action cancel);

    /// <summary>Shows a Scan's summary until it is dismissed or replaced.</summary>
    void ShowNote(string text);
}
