using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// One group of settings on a Preferences tab, such as the language on General. A tab shows when
/// at least one of its sections is visible, and its sections stack in the order they are given.
/// A feature adds its settings to the dialog by adding a section.
/// </summary>
public abstract class PreferencesSection
{
    protected PreferencesSection(PreferencesTab tab)
    {
        if (tab == PreferencesTab.None) throw new ArgumentOutOfRangeException(nameof(tab), "A section belongs to a Preferences tab.");
        Tab = tab;
    }

    /// <summary>The tab the section is on.</summary>
    public PreferencesTab Tab { get; }

    /// <summary>Whether any of the section's settings shows now.</summary>
    public virtual bool IsVisible => true;

    /// <summary>
    /// Builds the section's controls over the dialog's copy of the settings: on the first visit to
    /// its tab, once per dialog. Controls read their values from <paramref name="edit"/> and write
    /// every change back to it.
    /// </summary>
    public abstract Control Build(PreferencesEdit edit);

    /// <summary>
    /// Whether the values the section shows can be saved; called on Save and Apply, only once the
    /// section is built. A section with an invalid value shows the reason itself.
    /// </summary>
    public virtual bool Validate() => true;

    /// <summary>
    /// A drop-down list that picks one of <paramref name="values"/> for <paramref name="setting"/>,
    /// each shown as <paramref name="show"/> writes it. It starts at <paramref name="selected"/> (the
    /// first value when that is not listed), and each pick is written to <paramref name="edit"/> at once.
    /// </summary>
    protected static ComboBox Picker<T>(PreferencesEdit edit, Setting<T> setting, IReadOnlyList<T> values, Func<T, string> show, T selected, string name, double minWidth)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(values);
        var index = Math.Max(0, values.ToList().IndexOf(selected));
        var picker = new ComboBox
        {
            Name = name,
            ItemsSource = values.Select(show).ToList(),
            SelectedIndex = index,
            MinWidth = minWidth,
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0) edit.Set(setting, values[picker.SelectedIndex]);
        };
        return picker;
    }

    /// <summary>A check box for <paramref name="setting"/>; each click is written to <paramref name="edit"/> at once.</summary>
    protected static CheckBox Check(PreferencesEdit edit, Setting<bool> setting, string text, string name)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var box = new CheckBox { Name = name, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = edit.Get(setting) };
        box.IsCheckedChanged += (_, _) => edit.Set(setting, box.IsChecked == true);
        return box;
    }

    /// <summary>
    /// A row of controls after a label. The labels of every row on a page share one column, so
    /// the controls of stacked sections line up. Controls that do not fit beside each other wrap.
    /// </summary>
    protected static Control LabelledRow(string label, params Control[] controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var row = new WrapPanel { ItemSpacing = 12, LineSpacing = 4 };
        row.Children.AddRange(controls);
        Grid.SetColumn(row, 1);
        return new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "PreferencesLabel" },
                new ColumnDefinition(GridLength.Star),
            },
            Children = { text, row },
        };
    }
}
