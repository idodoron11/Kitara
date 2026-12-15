using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Kitara.App.Commands;
using Kitara.App.Frame;
using Kitara.App.Localisation;

namespace Kitara.App.Features.Toolbar;

/// <summary>
/// The header bar's button editor ("Configure Toolbar"): adds a button for a visible <b>Command</b>
/// or a separator after the selected button, sets the selected button's caption (and, for a toggle,
/// its caption while on), removes it and moves it. A button whose <b>Command</b> has no handler is
/// not listed and keeps its place among the others. Save (Enter) gives <see cref="Result"/>; Cancel
/// (Escape) leaves it null.
/// </summary>
public sealed partial class ToolbarEditorWindow : Window
{
    /// <summary>One entry of the Commands list: the <b>Command</b>'s name and its label.</summary>
    public sealed record Choice(string Command, string Label);

    /// <summary>One line of the Buttons list: the button's place among all the stored ones, and its text as it is now.</summary>
    public sealed class Row : AvaloniaObject
    {
        public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<Row, string>(nameof(Text), "");

        public Row(int index, string text)
        {
            Index = index;
            Text = text;
        }

        public int Index { get; }

        public string Text
        {
            get => GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }
    }

    private readonly CommandDispatcher _commands;
    private readonly List<HeaderButton> _buttons;
    private bool _showing;

    // For the XAML loader and previewer only.
    public ToolbarEditorWindow()
    {
        InitializeComponent();
        _commands = new CommandDispatcher();
        _buttons = [];
    }

    /// <param name="commands">The <b>Commands</b> that show, so may be picked.</param>
    /// <param name="buttons">The buttons as stored now.</param>
    public ToolbarEditorWindow(CommandDispatcher commands, IReadOnlyList<HeaderButton> buttons)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(buttons);
        InitializeComponent();
        _commands = commands;
        _buttons = [.. buttons];

        CommandPicker.ItemTemplate = new FuncDataTemplate<Choice>((choice, _) => new TextBlock { Text = choice?.Label, TextWrapping = TextWrapping.Wrap });
        ButtonList.ItemTemplate = new FuncDataTemplate<Row>((row, _) => row is null ? new TextBlock() : new TextBlock { TextWrapping = TextWrapping.Wrap, [!TextBlock.TextProperty] = row[!Row.TextProperty] });
        CommandPicker.ItemsSource = Choices();
        CommandPicker.SelectedIndex = 0;
        ButtonList.SelectionChanged += (_, _) => ShowSelected();
        CaptionBox.TextChanged += (_, _) => Change(b => b with { Caption = CaptionBox.Text ?? "" });
        OnCaptionBox.TextChanged += (_, _) => Change(b => b with { OnCaption = OnCaptionBox.Text ?? "" });
        ShowRows(selectIndex: null);
    }

    /// <summary>The buttons to store, after Save; null when the editor was cancelled or closed.</summary>
    public IReadOnlyList<HeaderButton>? Result { get; private set; }

    /// <summary>The separator first, then every visible <b>Command</b> that can take a button, by label.</summary>
    private List<Choice> Choices() =>
    [
        new Choice(HeaderButton.Separator, Strings.ToolbarSeparator),
        .. _commands.Visible
            .Where(c => c.IsAssignable && c.Name != HeaderButton.Separator)
            .Select(c => new Choice(c.Name, c.Label))
            .OrderBy(c => c.Label, StringComparer.CurrentCulture),
    ];

    private bool IsListed(HeaderButton button) => _commands.IsVisible(button.Command);

    private bool IsToggle(string command) => _commands.Visible.Any(c => c.Name == command && c.IsToggle);

    private static string TextOf(HeaderButton button) => button.IsSeparator ? Strings.ToolbarSeparator : button.CaptionFor(on: false);

    /// <summary>Lists the listed buttons and selects the one at <paramref name="selectIndex"/> among all.</summary>
    private void ShowRows(int? selectIndex)
    {
        var rows = _buttons.Select((b, i) => (Button: b, Index: i)).Where(x => IsListed(x.Button)).Select(x => new Row(x.Index, TextOf(x.Button))).ToList();
        ButtonList.ItemsSource = rows;
        ButtonList.SelectedItem = rows.FirstOrDefault(r => r.Index == selectIndex);
        ShowSelected();
    }

    private int? SelectedIndex => (ButtonList.SelectedItem as Row)?.Index;

    private void ShowSelected()
    {
        _showing = true;
        var button = SelectedIndex is { } index ? _buttons[index] : null;
        var hasCaption = button is { IsSeparator: false };
        CaptionBox.IsEnabled = hasCaption;
        CaptionBox.Text = hasCaption ? button!.Caption : "";
        OnCaptionBox.IsEnabled = hasCaption && IsToggle(button!.Command);
        OnCaptionBox.Text = OnCaptionBox.IsEnabled ? button!.OnCaption ?? "" : "";
        RemoveButton.IsEnabled = button is not null;
        MoveUpButton.IsEnabled = button is not null;
        MoveDownButton.IsEnabled = button is not null;
        _showing = false;
    }

    private void Change(Func<HeaderButton, HeaderButton> change)
    {
        if (_showing || ButtonList.SelectedItem is not Row row) return;
        _buttons[row.Index] = change(_buttons[row.Index]);
        row.Text = TextOf(_buttons[row.Index]);
    }

    private void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (CommandPicker.SelectedItem is not Choice choice) return;
        var button = choice.Command == HeaderButton.Separator
            ? new HeaderButton(HeaderButton.Separator, "")
            : new HeaderButton(choice.Command, HeaderButton.ActionOf(choice.Command), IsToggle(choice.Command) ? HeaderButton.ActionOf(choice.Command) : null);
        var at = SelectedIndex is { } index ? index + 1 : _buttons.Count;
        _buttons.Insert(at, button);
        ShowRows(at);
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedIndex is not { } index) return;
        _buttons.RemoveAt(index);
        // The next listed button, else the one before.
        var next = Enumerable.Range(index, _buttons.Count - index).Where(i => IsListed(_buttons[i])).Cast<int?>().FirstOrDefault()
            ?? Enumerable.Range(0, index).Where(i => IsListed(_buttons[i])).Cast<int?>().LastOrDefault();
        ShowRows(next);
    }

    private void OnMoveUpClick(object? sender, RoutedEventArgs e) => Move(-1);

    private void OnMoveDownClick(object? sender, RoutedEventArgs e) => Move(+1);

    /// <summary>Swaps the selected button with the listed one before or after it; unlisted ones stay where they are.</summary>
    private void Move(int direction)
    {
        if (SelectedIndex is not { } index) return;
        var other = index + direction;
        while (other >= 0 && other < _buttons.Count && !IsListed(_buttons[other])) other += direction;
        if (other < 0 || other >= _buttons.Count) return;
        (_buttons[index], _buttons[other]) = (_buttons[other], _buttons[index]);
        ShowRows(other);
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        Result = [.. _buttons];
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
