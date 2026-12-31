using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Localisation;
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
        var box = new CheckBox { Name = name, Content = Wrapped(text), IsChecked = edit.Get(setting) };
        box.IsCheckedChanged += (_, _) => edit.Set(setting, box.IsChecked == true);
        return box;
    }

    /// <summary>One radio button per choice for <paramref name="setting"/>, under each other and indented; each pick is written to <paramref name="edit"/> at once.</summary>
    /// <param name="group">Tells them apart from other radio buttons in the dialog.</param>
    protected static StackPanel Radios<T>(PreferencesEdit edit, Setting<T> setting, IEnumerable<(T Value, string Name)> choices, Func<T, string> textOf, string group)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(textOf);
        var panel = new StackPanel { Spacing = 2, Margin = Indent };
        panel.Children.AddRange(choices.Select(choice => Radio(edit, setting, choice.Value, textOf(choice.Value), choice.Name, group)));
        return panel;
    }

    /// <summary>The radio button that picks <paramref name="value"/> for <paramref name="setting"/>; the pick is written to <paramref name="edit"/> at once.</summary>
    /// <param name="group">As for <see cref="Radios"/>.</param>
    protected static RadioButton Radio<T>(PreferencesEdit edit, Setting<T> setting, T value, string text, string name, string group)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var radio = new RadioButton { Name = name, Content = Wrapped(text), GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(edit.Get(setting), value) };
        radio.IsCheckedChanged += (_, _) =>
        {
            if (radio.IsChecked == true) edit.Set(setting, value);
        };
        return radio;
    }

    /// <summary>How far what belongs under a control or label is set in.</summary>
    protected static Thickness Indent => new(16, 0, 0, 0);

    /// <summary>A text that wraps when the page is too narrow for it.</summary>
    protected static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>A box with a number of seconds for <paramref name="setting"/>; the Default when it is emptied.</summary>
    /// <param name="label">What it is read out as.</param>
    protected static NumericUpDown Seconds(PreferencesEdit edit, Setting<double> setting, double least, double most, decimal step, string label, string name)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(setting);
        var number = new NumericUpDown
        {
            Name = name,
            Minimum = (decimal)least,
            Maximum = (decimal)most,
            Value = (decimal)Math.Clamp(edit.Get(setting), least, most),
            Increment = step,
            FormatString = "0.##",
            MinWidth = 110,
        };
        AutomationProperties.SetName(number, label);
        number.ValueChanged += (_, _) => edit.Set(setting, number.Value is { } value ? (double)value : setting.Default);
        return number;
    }

    /// <summary>What a number of seconds is for, the number and its unit, beside each other or wrapped.</summary>
    protected static WrapPanel SecondsRow(Control label, NumericUpDown seconds)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(seconds);
        label.VerticalAlignment = VerticalAlignment.Center;
        return new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 4,
            Children = { label, seconds, new TextBlock { Text = Strings.CrossfadeUnit, VerticalAlignment = VerticalAlignment.Center } },
        };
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
