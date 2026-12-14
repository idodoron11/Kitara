using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>The Preferences dialog's copy of the settings, as its sections see it: every change is announced, so the dialog's buttons follow it.</summary>
public sealed class PreferencesEdit
{
    private readonly ISettingsEdit _edit;

    internal PreferencesEdit(ISettingsEdit edit) => _edit = edit;

    /// <summary>Raised after each change to the copy.</summary>
    public event EventHandler? Changed;

    /// <summary>The value in the copy.</summary>
    public T Get<T>(Setting<T> setting) => _edit.Get(setting);

    /// <summary>Changes the value in the copy only; Save or Apply puts it in place.</summary>
    public void Set<T>(Setting<T> setting, T value)
    {
        _edit.Set(setting, value);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal bool HasChanges => _edit.HasChanges;

    internal bool RequiresRestart => _edit.RequiresRestart;

    internal void Commit() => _edit.Commit();
}
