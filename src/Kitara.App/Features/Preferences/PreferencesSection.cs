using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
    /// A row of controls after a label. The labels of every row on a page share one column, so
    /// the controls of stacked sections line up.
    /// </summary>
    protected static Control LabelledRow(string label, params Control[] controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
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
