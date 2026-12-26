using Avalonia.Controls;
using Kitara.App.Features.Startup;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Player: what happens to the last session's playback at start-up. A change applies at the next start.</summary>
public sealed class OnStartupSection() : PreferencesSection(PreferencesTab.Player)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var playback = edit.Get(StartAndCloseSettings.ResumePlayback); // wins when both are set
        var position = !playback && edit.Get(StartAndCloseSettings.ResumePosition);
        return LabelledRow(
            Strings.OnStartupLabel,
            Choice("StartupDoNothing", Strings.OnStartupDoNothing, !playback && !position, resumePlayback: false, resumePosition: false),
            Choice("StartupResumePlayback", Strings.OnStartupResumePlayback, playback, resumePlayback: true, resumePosition: false),
            Choice("StartupResumePosition", Strings.OnStartupResumePosition, position, resumePlayback: false, resumePosition: true));

        RadioButton Choice(string name, string text, bool isChecked, bool resumePlayback, bool resumePosition)
        {
            var button = new RadioButton { Name = name, Content = text, GroupName = "OnStartup", IsChecked = isChecked };
            button.IsCheckedChanged += (_, _) =>
            {
                if (button.IsChecked != true) return;
                edit.Set(StartAndCloseSettings.ResumePlayback, resumePlayback);
                edit.Set(StartAndCloseSettings.ResumePosition, resumePosition);
            };
            return button;
        }
    }
}
