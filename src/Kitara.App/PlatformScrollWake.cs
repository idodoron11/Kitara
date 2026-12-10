using Kitara.App.Controls.TrackList;
using Kitara.Platform;

namespace Kitara.App;

/// <summary>Platform's wake-up timer for the running OS, as the track list's <see cref="IScrollWake"/>.</summary>
internal sealed class PlatformScrollWake(ScrollWake wake) : IScrollWake
{
    public void Poke() => wake.Poke();
}
