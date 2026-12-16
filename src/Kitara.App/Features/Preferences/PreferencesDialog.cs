using Avalonia.Controls;
using Kitara.App.Frame;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// Opens the Preferences dialog, one at a time, over the settings store, and remembers for the
/// session which tab was last used: the dialog opens there again until Kitara exits.
/// </summary>
/// <param name="settings">The settings the dialog edits; its position is kept there as <b>UI state</b>.</param>
/// <param name="sections">Makes the sections for each opening, since a section holds its controls.</param>
/// <param name="exit">How Restart restarts Kitara.</param>
/// <param name="screens">The screens the dialog's remembered position is checked against; by default the platform's.</param>
public sealed class PreferencesDialog(ISettingsStore settings, Func<IReadOnlyList<PreferencesSection>> sections, IApplicationExit exit, IScreenList? screens = null)
{
    private PreferencesTab _lastTab = PreferencesTab.General;
    private PreferencesWindow? _open;

    /// <summary>
    /// Shows the dialog over <paramref name="owner"/> and completes when it closes. With
    /// <paramref name="onlyTab"/>, it shows that tab alone. When the dialog is already open, it is
    /// brought to the front instead.
    /// </summary>
    public async Task ShowAsync(Window owner, PreferencesTab? onlyTab = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_open is not null)
        {
            _open.Activate();
            return;
        }

        var window = new PreferencesWindow(settings, sections(), exit, onlyTab, onlyTab ?? _lastTab, screens);
        _open = window;
        if (onlyTab is null) window.TabChanged += (_, tab) => _lastTab = tab;
        window.Closed += (_, _) => _open = null;
        await window.ShowDialog(owner);
    }
}
