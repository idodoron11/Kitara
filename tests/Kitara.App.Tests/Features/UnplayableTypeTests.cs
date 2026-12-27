using Avalonia.Headless.XUnit;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// A type the scan adds but Kitara cannot play yet (OptimFROG): playing its track shows the typed
/// error in the message bar.
/// </summary>
public sealed class UnplayableTypeTests : PlaybackTestBase
{
    [AvaloniaFact]
    public async Task Playing_an_added_optimfrog_track_shows_that_its_format_is_not_supported()
    {
        // An OptimFROG-like file (header, filler, APEv2 tag) until the owner's encoder-made file is
        // committed: Kitara's FFmpeg has no OptimFROG demuxer either way.
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        var path = Path.Combine(music, "Frog Song.ofr");
        File.WriteAllBytes(path, [.. "OFR "u8, .. new byte[30_000]]);
        TaggedMedia.Edit(path, file =>
            ((TagLib.Ape.Tag)file.GetTag(TagLib.TagTypes.Ape, create: true)).SetValue("Title", "Frog Song"));
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        await viewModel.TrackList.AddCommand.ExecuteAsync(new[] { music });
        UiWaitUntil(() => viewModel.TrackList.Rows?.Count == 1, "the OptimFROG track is listed");

        await _nowPlaying.PlayNowAsync(viewModel.TrackList.Rows.Tracks, 0);

        UiWaitUntil(() => viewModel.Message.IsVisible && viewModel.Message.Text.StartsWith("Can't play", StringComparison.Ordinal), "the message shows");
        Assert.Equal("Can't play “Frog Song.ofr”: its format is not supported.", viewModel.Message.Text);
        Assert.NotEqual(PlayerState.Playing, _player.Current.State);
    }
}
