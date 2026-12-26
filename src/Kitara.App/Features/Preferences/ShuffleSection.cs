using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Now Playing: how shuffle orders the <b>Now Playing list</b>. A change applies at once.</summary>
public sealed class ShuffleSection() : PreferencesSection(PreferencesTab.NowPlaying)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        RadioButton Choice(ShuffleMode mode, string text, string name)
        {
            var choice = new RadioButton { Name = name, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, GroupName = "ShuffleMode", IsChecked = edit.Get(NowPlayingSettings.ShuffleMode) == mode };
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) edit.Set(NowPlayingSettings.ShuffleMode, mode);
            };
            return choice;
        }

        var artist = Choice(ShuffleMode.Artist, Strings.ShuffleDifferentArtist, "ShuffleArtist");
        AutomationProperties.SetName(artist, Strings.ShuffleArtistName);
        var bias = new Slider
        {
            Name = "ShuffleSameArtistBias",
            Minimum = -1,
            Maximum = 1,
            SmallChange = 0.1,
            LargeChange = 0.5,
            Width = 120,
            VerticalAlignment = VerticalAlignment.Center,
            Value = edit.Get(NowPlayingSettings.ShuffleSameArtistBias),
            IsEnabled = artist.IsChecked == true,
        };
        AutomationProperties.SetName(bias, Strings.ShuffleArtistName);
        bias.ValueChanged += (_, _) => edit.Set(NowPlayingSettings.ShuffleSameArtistBias, bias.Value);
        artist.IsCheckedChanged += (_, _) => bias.IsEnabled = artist.IsChecked == true;

        var albumTracks = Check(edit, NowPlayingSettings.ShuffleAlbumTracks, Strings.ShuffleAlbumTracks, "ShuffleAlbumTracks");
        albumTracks.Margin = new Thickness(16, 0, 0, 0);
        var byAlbum = new CheckBox
        {
            Name = "ShuffleSelectByAlbum",
            Content = new TextBlock { Text = Strings.ShuffleSelectByAlbum, TextWrapping = TextWrapping.Wrap },
            IsChecked = edit.Get(NowPlayingSettings.ShuffleBy) == ShuffleBy.Album,
        };
        albumTracks.IsEnabled = byAlbum.IsChecked == true;
        byAlbum.IsCheckedChanged += (_, _) =>
        {
            edit.Set(NowPlayingSettings.ShuffleBy, byAlbum.IsChecked == true ? ShuffleBy.Album : ShuffleBy.Track);
            albumTracks.IsEnabled = byAlbum.IsChecked == true;
        };

        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.ShuffleSettingsHeader, FontWeight = FontWeight.SemiBold },
                new WrapPanel
                {
                    ItemSpacing = 32,
                    LineSpacing = 8,
                    Children =
                    {
                        new StackPanel
                        {
                            Spacing = 2,
                            Children =
                            {
                                Choice(ShuffleMode.Random, Strings.ShuffleRandom, "ShuffleRandom"),
                                new StackPanel
                                {
                                    Orientation = Orientation.Horizontal,
                                    Spacing = 8,
                                    Children = { artist, bias, new TextBlock { Text = Strings.ShuffleSameArtist, VerticalAlignment = VerticalAlignment.Center } },
                                },
                                Choice(ShuffleMode.HigherRated, Strings.ShuffleHigherRated, "ShuffleHigherRated"),
                                Choice(ShuffleMode.RecentlyAdded, Strings.ShuffleRecentlyAdded, "ShuffleRecentlyAdded"),
                            },
                        },
                        new StackPanel { Spacing = 2, Children = { byAlbum, albumTracks } },
                    },
                },
            },
        };
    }
}
