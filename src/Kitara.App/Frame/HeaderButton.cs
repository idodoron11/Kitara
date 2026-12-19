using System.Text.Json.Serialization;
using Kitara.App.Commands;
using Kitara.Settings;

namespace Kitara.App.Frame;

/// <summary>
/// One command button on the header bar, as stored: the <b>Command</b> it runs, by name, and its
/// caption. A toggle <b>Command</b>'s button also has the caption it shows while the toggle is on.
/// A <see cref="Separator"/> entry is a separator between buttons.
/// </summary>
/// <param name="Command">The <b>Command</b>'s name, or <see cref="Separator"/>.</param>
/// <param name="Caption">The caption (a toggle's while it is off); when blank, the <b>Command</b>'s action is shown.</param>
/// <param name="OnCaption">A toggle's caption while it is on; null for other <b>Commands</b> (the caption is shown).</param>
public sealed record HeaderButton(string Command, string Caption, string? OnCaption = null)
{
    /// <summary>The name of the separator entry (a <b>Command</b> that does nothing).</summary>
    public const string Separator = "ViewToolbarSeparator";

    [JsonIgnore]
    public bool IsSeparator => Command == Separator;

    /// <summary>The caption to show while the toggle is <paramref name="on"/> (or always, for a <b>Command</b> that is not a toggle).</summary>
    public string CaptionFor(bool on)
    {
        var caption = on && !string.IsNullOrWhiteSpace(OnCaption) ? OnCaption : Caption;
        return string.IsNullOrWhiteSpace(caption) ? ActionOf(Command) : caption;
    }

    /// <summary>
    /// The default caption for <paramref name="command"/>: its label without the group before the
    /// colon ("Play/Pause" for "Playback: Play/Pause").
    /// </summary>
    public static string ActionOf(string command)
    {
        var label = CommandCatalogue.All.FirstOrDefault(c => c.Name == command)?.Label ?? command;
        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        return colon < 0 ? label : label[(colon + 2)..];
    }
}

/// <summary>The header bar's settings.</summary>
public static class HeaderBarSettings
{
    /// <summary>The command buttons, in order, with separators as entries. <b>Default</b>: none, as on a fresh install.</summary>
    public static readonly Setting<IReadOnlyList<HeaderButton>> Buttons =
        Setting.Preference<IReadOnlyList<HeaderButton>>("headerBar.buttons", [], HeaderBarJson.Default.IReadOnlyListHeaderButton, PreferencesTab.Layout1);

    /// <summary>Whether the header bar shows (<b>UI state</b>). <b>Default</b>: shown.</summary>
    public static readonly Setting<bool> Visible =
        Setting.UiState("headerBar.visible", true, HeaderBarJson.Default.Boolean);
}

/// <summary>The source-generated serialisers of the header bar's settings (no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IReadOnlyList<HeaderButton>))]
[JsonSerializable(typeof(bool))]
internal sealed partial class HeaderBarJson : JsonSerializerContext;
