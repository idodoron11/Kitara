using Avalonia.Headless.XUnit;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// A type the scan adds but Kitara cannot play yet (OptimFROG): playing its track shows the typed
/// error in the message bar.
/// </summary>
public sealed class UnplayableTypeTests : MainWindowTestBase
{
    [AvaloniaFact]
    public async Task Playing_an_added_optimfrog_track_shows_that_its_format_is_not_supported()
    {
        // An OptimFROG-like file (header, filler, APEv2 tag) until the owner's encoder-made file is
        // committed: Kitara's FFmpeg has no OptimFROG demuxer either way.
        var path = Path.Combine(_music, "Frog Song.ofr");
        File.WriteAllBytes(path, [.. "OFR "u8, .. new byte[30_000]]);
        TaggedMedia.Edit(path, file =>
            ((TagLib.Ape.Tag)file.GetTag(TagLib.TagTypes.Ape, create: true)).SetValue("Title", "Frog Song"));
        await AddMusicAsync(1);

        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, 0);

        UiWaitUntil(() => _viewModel.Message.IsVisible && _viewModel.Message.Text.StartsWith("Can't play", StringComparison.Ordinal), "the message shows");
        Assert.Equal("Can't play “Frog Song.ofr”: its format is not supported.", _viewModel.Message.Text);
        Assert.NotEqual(PlayerState.Playing, _player.Current.State);
    }
}
