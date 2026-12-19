using System.Text.Json.Serialization.Metadata;

namespace Kitara.Settings;

/// <summary>Which file a setting is kept in.</summary>
public enum SettingScope
{
    /// <summary>A <b>Preference</b>: a choice the user makes, kept in the preferences file.</summary>
    Preferences,

    /// <summary><b>UI state</b>: what Kitara remembers about its windows, kept in its own file that is safe to lose.</summary>
    UiState,
}

/// <summary>The Preferences dialog's tabs, in the dialog's order. <see cref="None"/> is for <b>UI state</b>.</summary>
public enum PreferencesTab
{
    None,
    General,
    Layout1,
    Layout2,
    Hotkeys,
    Player,
    NowPlaying,
    Library,
    Tags1,
    Tags2,
    SortingGrouping,
    Internet,
    CdRipping,
    Tools,
    FileConverters,
    Devices,
    Plugins,
}

/// <summary>
/// One setting's declaration: its stable dotted ID (the key in its file, never renamed), its scope,
/// its <b>Default</b>, whether a change takes effect only after a restart, and the Preferences tab
/// it belongs to. Declare each once, as a static field, with <see cref="Setting.Preference{T}"/> or
/// <see cref="Setting.UiState{T}"/>.
/// </summary>
public abstract class Setting
{
    private protected Setting(string id, SettingScope scope, PreferencesTab tab, bool requiresRestart)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Scope = scope;
        Tab = tab;
        RequiresRestart = requiresRestart;
    }

    /// <summary>The stable dotted ID, such as <c>player.output.device</c>.</summary>
    public string Id { get; }

    public SettingScope Scope { get; }

    /// <summary>The Preferences tab that shows the setting; <see cref="PreferencesTab.None"/> for <b>UI state</b>.</summary>
    public PreferencesTab Tab { get; }

    /// <summary>Whether a change takes effect only after Kitara restarts.</summary>
    public bool RequiresRestart { get; }

    /// <summary>Declares a <b>Preference</b>, serialised with <paramref name="json"/> (System.Text.Json source generation).</summary>
    public static Setting<T> Preference<T>(string id, T @default, JsonTypeInfo<T> json, PreferencesTab tab, bool requiresRestart = false) =>
        new(id, SettingScope.Preferences, @default, json, tab, requiresRestart);

    /// <summary>Declares a <b>UI state</b> value, serialised with <paramref name="json"/> (System.Text.Json source generation).</summary>
    public static Setting<T> UiState<T>(string id, T @default, JsonTypeInfo<T> json) =>
        new(id, SettingScope.UiState, @default, json, PreferencesTab.None, requiresRestart: false);

    public override string ToString() => Id;
}

/// <summary>A setting whose value is a <typeparamref name="T"/>.</summary>
public sealed class Setting<T> : Setting
{
    internal Setting(string id, SettingScope scope, T @default, JsonTypeInfo<T> json, PreferencesTab tab, bool requiresRestart)
        : base(id, scope, tab, requiresRestart)
    {
        ArgumentNullException.ThrowIfNull(json);
        Default = @default;
        Json = json;
    }

    /// <summary>The value the setting has until the user changes it.</summary>
    public T Default { get; }

    /// <summary>The source-generated serialiser of the value.</summary>
    internal JsonTypeInfo<T> Json { get; }
}
