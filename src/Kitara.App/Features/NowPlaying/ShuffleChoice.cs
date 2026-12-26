using Kitara.App.Commands;
using Kitara.Playback;

namespace Kitara.App.Features.NowPlaying;

/// <summary>One item of Controls ▸ Shuffle Settings.</summary>
/// <param name="Action">The menu-only action it runs.</param>
/// <param name="IsInEffect">Whether the settings are what it chooses, so the menu ticks it.</param>
/// <param name="Choose">The settings with its choice made.</param>
public sealed record ShuffleChoice(string Action, Func<ShuffleSettings, bool> IsInEffect, Func<ShuffleSettings, ShuffleSettings> Choose)
{
    private const double MenuBias = 0.5;

    /// <summary>
    /// The items. An artist item puts the slider halfway to its end, unless it is on that side already;
    /// in the middle the artist goes on more often than by chance, so that counts as the same artist's side.
    /// </summary>
    public static IReadOnlyList<ShuffleChoice> All { get; } =
    [
        ForMode(MainMenu.ShuffleRandomly, ShuffleMode.Random),
        ForMode(MainMenu.ShuffleHigherRatedFirst, ShuffleMode.HigherRated),
        ForMode(MainMenu.ShuffleRecentFirst, ShuffleMode.RecentlyAdded),
        new(
            MainMenu.ShuffleSameArtist,
            settings => settings is { Mode: ShuffleMode.Artist, SameArtistBias: >= 0 },
            settings => settings with { Mode = ShuffleMode.Artist, SameArtistBias = settings.SameArtistBias > 0 ? settings.SameArtistBias : MenuBias }),
        new(
            MainMenu.ShuffleDifferentArtist,
            settings => settings is { Mode: ShuffleMode.Artist, SameArtistBias: < 0 },
            settings => settings with { Mode = ShuffleMode.Artist, SameArtistBias = settings.SameArtistBias < 0 ? settings.SameArtistBias : -MenuBias }),
        new(MainMenu.ShuffleIndividually, settings => settings.By == ShuffleBy.Track, settings => settings with { By = ShuffleBy.Track }),
        new(MainMenu.ShuffleByAlbum, settings => settings.By == ShuffleBy.Album, settings => settings with { By = ShuffleBy.Album }),
    ];

    /// <summary>The item that runs <paramref name="action"/>; null when it is no shuffle setting.</summary>
    public static ShuffleChoice? Find(string action) => All.FirstOrDefault(choice => choice.Action == action);

    private static ShuffleChoice ForMode(string action, ShuffleMode mode) =>
        new(action, settings => settings.Mode == mode, settings => settings with { Mode = mode });
}
