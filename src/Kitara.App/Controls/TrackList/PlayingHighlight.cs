namespace Kitara.App.Controls.TrackList;

/// <summary>How a list sets off the row that plays, besides its playing marker.</summary>
public enum PlayingHighlight
{
    /// <summary>Not at all.</summary>
    None,

    /// <summary>It is selected when it starts to play.</summary>
    SelectRow,

    /// <summary>Its text has a colour of its own.</summary>
    ColourText,
}
