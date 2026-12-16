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
        var familyPicker = Picker(edit, FontSettings.Family, familyValues, f => f.Length == 0 ? Strings.FontDefault : f, stored, "FontFamilyPicker", minWidth: 200);
        familyPicker.MaxDropDownHeight = 400;

        // A stored size that is not listed is listed too, in its place.
        var sizes = Sizes.ToList();
        var storedSize = FontSettings.UsableSize(edit.Get(FontSettings.Size));
        if (!sizes.Contains(storedSize))
        {
            sizes.Add(storedSize);
            sizes.Sort();
        }

        var sizePicker = Picker(edit, FontSettings.Size, sizes, s => s.ToString(CultureInfo.CurrentCulture), storedSize, "FontSizePicker", minWidth: 70);

        var sizeLabel = new TextBlock { Text = Strings.FontSizeLabel, VerticalAlignment = VerticalAlignment.Center };
        return LabelledRow(Strings.FontLabel, familyPicker, sizeLabel, sizePicker);
    }
}
