using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// Layout (1): the base font, a family picked from Default (the OS UI font) and the installed
/// families, and a size in points. A change applies at once.
/// </summary>
public sealed class FontSection() : PreferencesSection(PreferencesTab.Layout1)
{
    /// <summary>The sizes in the picker, in points, as a font dialog lists them.</summary>
    private static readonly double[] Sizes = [7, 8, 9, 10, 11, 12, 13, 14, 16, 18, 20];

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        // Default first, then the installed families by name. A stored family that is not
        // installed is listed too, so the picker shows what is stored.
        var families = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct()
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var stored = edit.Get(FontSettings.Family);
        if (stored.Length > 0 && !families.Contains(stored)) families.Insert(0, stored);
        var familyValues = new List<string> { "" };
        familyValues.AddRange(families);
        var familyPicker = new ComboBox
        {
            Name = "FontFamilyPicker",
            ItemsSource = familyValues.Select(f => f.Length == 0 ? Strings.FontDefault : f).ToList(),
            SelectedIndex = Math.Max(0, familyValues.IndexOf(stored)),
            MinWidth = 200,
            MaxDropDownHeight = 400,
        };
        familyPicker.SelectionChanged += (_, _) =>
        {
            if (familyPicker.SelectedIndex >= 0) edit.Set(FontSettings.Family, familyValues[familyPicker.SelectedIndex]);
        };

        // A stored size that is not listed is listed too, in its place.
        var sizes = Sizes.ToList();
        var storedSize = FontSettings.UsableSize(edit.Get(FontSettings.Size));
        if (!sizes.Contains(storedSize))
        {
            sizes.Add(storedSize);
            sizes.Sort();
        }

        var sizePicker = new ComboBox
        {
            Name = "FontSizePicker",
            ItemsSource = sizes.Select(s => s.ToString(CultureInfo.CurrentCulture)).ToList(),
            SelectedIndex = sizes.IndexOf(storedSize),
            MinWidth = 70,
        };
        sizePicker.SelectionChanged += (_, _) =>
        {
            if (sizePicker.SelectedIndex >= 0) edit.Set(FontSettings.Size, sizes[sizePicker.SelectedIndex]);
        };

        var sizeLabel = new TextBlock { Text = Strings.FontSizeLabel, VerticalAlignment = VerticalAlignment.Center };
        return LabelledRow(Strings.FontLabel, familyPicker, sizeLabel, sizePicker);
    }
}
