using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>Which device plays.</summary>
public sealed partial class Player
{
    public void SetOutputDevice(AudioDevice? device) => TryPost(() =>
    {
        if (_engine.OutputDevice == device) return;
        _engine.OutputDevice = device;
        _missingDevice = null; // that was about another choice
        MoveOutput();
    });

    // On a thread of Audio's, and more often than there is a change: by the time this runs the output may have been opened anew.
    private void OnDefaultDeviceChanged(object? sender, EventArgs e) => TryPost(() =>
    {
        if (_engine.HasDefaultDeviceMoved) MoveOutput();
    });

    /// <summary>
    /// Goes on with the device to play on now, wherever playback is: also in the middle of a fade, a seek or a
    /// crossfade, which then go on there. Nothing starts by itself meanwhile. False when there is no output any more, which is then published.
    /// </summary>
    private bool MoveOutput()
    {
        KeepFromJoining();
        HoldCrossfade();
        var moved = _engine.ReopenOutput();
        if (moved != AudioError.None)
        {
            var wasOpen = _current.IsPlayingOrPaused;
            EndFade();
            _engine.Close();
            if (wasOpen) Fail(new PlayerError(moved, _current.Path!, "The output device could not be opened."));
            return false;
        }

        // Its time counts from here: the change can have taken more than a fade may.
        if (_fade is not null)
        {
            var fade = _fade with { };
            EndFade();
            BeginFade(fade);
            if (IsCrossfadePending) StartCrossfadeInTime(fade);
        }

        JoinWhenReady();
        if (_current.IsPlayingOrPaused) Publish(_fade is null ? _current with { Position = _engine.Position } : _current);
        return true;
    }
}
