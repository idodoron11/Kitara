using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>General: the language Kitara's interface is shown in, picked from the listed languages. A change takes effect after a restart.</summary>
public sealed class LanguageSection(Languages languages) : PreferencesSection(PreferencesTab.General)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var picker = new ComboBox
        {
            Name = "LanguagePicker",
            ItemsSource = languages.Choices,
            ItemTemplate = new FuncDataTemplate<Language>((language, _) => new TextBlock { Text = language?.Name }),
            SelectedItem = languages.Resolve(edit.Get(languages.Setting)),
            MinWidth = 200,
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is Language language) edit.Set(languages.Setting, language.Tag);
        };
        return LabelledRow(Strings.LanguageLabel, picker);
    }
}
