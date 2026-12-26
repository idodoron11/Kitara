namespace Kitara.App;

/// <summary>
/// Ending Kitara from a <b>Command</b>: exiting, or exiting and starting again with the same
/// arguments. Either closes every window and saves the settings first. The composition root gives
/// the desktop one; tests give a fake.
/// </summary>
public interface IApplicationExit
{
    void Exit();

    void Restart();

    /// <summary>Whether the windows close now for a restart, which the user has already asked for.</summary>
    bool IsRestarting => false;
}
