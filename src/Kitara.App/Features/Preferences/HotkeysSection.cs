using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Kitara.App.Commands;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// The Hotkeys tab: every visible <b>Command</b> that can take a <b>Hotkey</b>, with its key, a
/// search filter, a box that captures a key combination, Assign and Delete, and the
/// <b>Commands</b> of the mouse's two side buttons. Each <b>Command</b> has one key and each key one
/// <b>Command</b>: assigning a key another <b>Command</b> holds asks first. Keys the OS or text editing
/// needs are refused. Changes go to the dialog's copy; the global flag of each key is kept as it is.
/// </summary>
/// <param name="commands">The <b>Commands</b> that show, and the ones that run, in the main window.</param>
/// <param name="os">The OS whose default keys and reserved keys apply, and whose way of writing keys is used.</param>
public sealed class HotkeysSection(CommandDispatcher commands, HostOs os) : PreferencesSection(PreferencesTab.Hotkeys)
{
    /// <summary>One line of the list: the <b>Command</b>'s name, its label and its key as shown (empty for none).</summary>
    public sealed record Row(string Command, string Action, string Hotkey);

    private const double HotkeyColumnWidth = 170;

    private static readonly Key[] ModifierKeys =
        [Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.LeftShift, Key.RightShift, Key.LWin, Key.RWin];

    private static readonly Key[] AlwaysReserved = [Key.CapsLock, Key.NumLock, Key.Escape];

    // Copy, cut and paste, and Ctrl+Delete, which text editing needs; with Cmd on macOS.
    private static readonly Key[] ReservedWithCommandKey = [Key.C, Key.X, Key.V, Key.Delete];

    // macOS's own: quit, hide, settings and close window.
    private static readonly Key[] MacReservedWithCmd = [Key.Q, Key.H, Key.OemComma, Key.W];

    /// <summary>Whether <paramref name="key"/> is reserved on <paramref name="os"/>, so it can never be a <b>Hotkey</b>.</summary>
    public static bool IsReserved(Hotkey key, HostOs os)
    {
        if (AlwaysReserved.Contains(key.Key)) return true;
        var commandKey = os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        if (key.Modifiers == commandKey && ReservedWithCommandKey.Contains(key.Key)) return true;
        return os == HostOs.MacOS && key.Modifiers == KeyModifiers.Meta && MacReservedWithCmd.Contains(key.Key);
    }

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return new Page(this, edit).Root;
    }

    private static string LabelOf(string command) =>
        CommandCatalogue.All.FirstOrDefault(c => c.Name == command)?.Label ?? command;

    /// <summary>The tab's controls and what they hold while the dialog is open.</summary>
    private sealed class Page
    {
        private readonly HotkeysSection _section;
        private readonly PreferencesEdit _edit;
        private readonly TextBox _search;
        private readonly ListBox _list;
        private readonly TextBox _capture;
        private readonly TextBlock _warning;
        private HotkeyTable _table;
        private Hotkey? _captured;

        public Page(HotkeysSection section, PreferencesEdit edit)
        {
            _section = section;
            _edit = edit;
            _table = HotkeyTable.Read(section.Os, edit.Get(HotkeySettings.Keys));

            _search = new TextBox { Name = "HotkeySearch", Width = 260 };
            _search.TextChanged += (_, _) => ShowRows();

            _list = new ListBox
            {
                Name = "HotkeyList",
                Height = 220,
                ItemTemplate = new FuncDataTemplate<Row>((row, _) => RowView(row?.Action, row?.Hotkey, header: false)),
                // Compact rows, as a list of settings has.
                Styles =
                {
                    new Style(x => x.OfType<ListBoxItem>())
                    {
                        Setters =
                        {
                            new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 3)),
                            new Setter(Layoutable.MinHeightProperty, 0d),
                        },
                    },
                },
            };
            _list.SelectionChanged += (_, _) => ShowWarning();
            var header = RowView(Strings.HotkeysActionColumn, Strings.HotkeysKeyColumn, header: true);

            _capture = new TextBox { Name = "HotkeyCapture", Width = 200, IsReadOnly = true };
            _capture.AddHandler(InputElement.KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
            _capture.AddHandler(InputElement.KeyUpEvent, OnCaptureKeyUp, RoutingStrategies.Tunnel);
            var assign = new Button { Name = "AssignButton", Content = Strings.HotkeysAssign, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            assign.Click += (_, _) => _ = AssignAsync();
            var delete = new Button { Name = "DeleteButton", Content = Strings.HotkeysDelete, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            delete.Click += (_, _) => _ = DeleteAsync();
            _warning = new TextBlock { Name = "HotkeyWarning", IsVisible = false, TextWrapping = TextWrapping.Wrap };

            var mouseLabel = new TextBlock { Name = "MouseButtonsLabel", Text = Strings.HotkeysMouseButtons };
            var listed = new Border
            {
                BorderThickness = new Thickness(1),
                Child = new StackPanel { Children = { header, _list } },
            };
            listed[!Border.BorderBrushProperty] = listed.GetResourceObservable("K.PreferencesBorder").ToBinding();

            Root = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    LabelledRow(Strings.HotkeysSearchLabel, _search),
                    listed,
                    LabelledRow(Strings.HotkeysCaptureLabel, _capture, assign, delete),
                    new Panel { MinHeight = 16, Children = { _warning } },
                    mouseLabel,
                    LabelledRow(Strings.HotkeysMouseXButton1, MousePicker("MouseXButton1Picker", HotkeySettings.MouseXButton1)),
                    LabelledRow(Strings.HotkeysMouseXButton2, MousePicker("MouseXButton2Picker", HotkeySettings.MouseXButton2)),
                },
            };
            ShowRows();
        }

        public Control Root { get; }

        private HostOs Os => _section.Os;

        private Window? Owner => TopLevel.GetTopLevel(Root) as Window;

        private static Control RowView(string? action, string? hotkey, bool header)
        {
            var actionText = new TextBlock { Text = action, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var keyText = new TextBlock { Text = hotkey, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(keyText, 1);
            var grid = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(HotkeyColumnWidth, GridUnitType.Pixel) },
                Children = { actionText, keyText },
            };
            if (!header) return grid;
            actionText.Name = "HotkeyActionHeader";
            keyText.Name = "HotkeyKeyHeader";
            // The header lines up with the list's item text.
            grid.Margin = new Thickness(12, 4);
            return grid;
        }

        private void ShowRows()
        {
            var selected = (_list.SelectedItem as Row)?.Command;
            var filter = _search.Text ?? "";
            var rows = _section.Commands.Visible
                .Where(c => c.IsAssignable)
                .Select(c => new Row(c.Name, c.Label, _table.KeyOf(c.Name)?.ToDisplayString(Os) ?? ""))
                .Where(r => r.Action.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(r => r.Action, StringComparer.CurrentCulture)
                .ToList();
            _list.ItemsSource = rows;
            _list.SelectedItem = rows.FirstOrDefault(r => r.Command == selected);
        }

        private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
        {
            // Tab and Shift+Tab still move between the controls.
            if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None) return;
            e.Handled = true;
            if (ModifierKeys.Contains(e.Key))
            {
                _captured = null;
                _capture.Text = Hotkey.ModifiersDisplayString(e.KeyModifiers, Os);
                ShowWarning();
                return;
            }

            var pressed = new Hotkey(e.Key, e.KeyModifiers);
            if (IsReserved(pressed, Os))
            {
                _captured = null;
                _capture.Text = "";
                ShowWarning();
                if (Owner is { } owner) _ = MessageDialog.ShowAsync(owner, Message.Format(Strings.HotkeysReserved, ("key", pressed.ToDisplayString(Os))));
                return;
            }

            _captured = pressed;
            _capture.Text = pressed.ToDisplayString(Os);
            ShowWarning();
        }

        /// <summary>A capture of modifiers alone is cleared when they are let go.</summary>
        private void OnCaptureKeyUp(object? sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (_captured is null) _capture.Text = "";
        }

        /// <summary>While the captured key belongs to another <b>Command</b>, says which.</summary>
        private void ShowWarning()
        {
            var holder = _captured is { } key ? _table.HolderOf(key) : null;
            var show = holder is not null && holder.Command != (_list.SelectedItem as Row)?.Command;
            _warning.IsVisible = show;
            _warning.Text = show ? Message.Format(Strings.HotkeysKeyTaken, ("action", LabelOf(holder!.Command))) : null;
        }

        private async Task AssignAsync()
        {
            if (Owner is not { } owner) return;
            if (_list.SelectedItem is not Row row)
            {
                await MessageDialog.ShowAsync(owner, Strings.HotkeysSelectActionFirst);
                return;
            }
            if (_captured is not { } key) return;

            var holder = _table.HolderOf(key);
            if (holder is not null && holder.Command != row.Command)
            {
                var question = Message.Format(Strings.HotkeysReassign,
                    ("key", key.ToDisplayString(Os)), ("holder", LabelOf(holder.Command)), ("action", row.Action));
                if (await MessageDialog.AskYesNoAsync(owner, question) != MessageAnswer.Yes) return;
            }
            Change(_table.Assign(row.Command, key));
        }

        private async Task DeleteAsync()
        {
            if (Owner is not { } owner) return;
            if (_list.SelectedItem is not Row row)
            {
                await MessageDialog.ShowAsync(owner, Strings.HotkeysSelectActionFirst);
                return;
            }
            if (_table.KeyOf(row.Command) is null) return;
            if (await MessageDialog.AskYesNoAsync(owner, Strings.HotkeysDeleteConfirm) != MessageAnswer.Yes) return;
            Change(_table.Delete(row.Command));
        }

        private void Change(HotkeyTable table)
        {
            _table = table;
            _edit.Set(HotkeySettings.Keys, table.Differences);
            ShowRows();
            ShowWarning();
        }

        /// <summary>
        /// A mouse side button's picker: none, then the visible <b>Commands</b> that can take a
        /// <b>Hotkey</b>. A stored <b>Command</b> that is hidden (its feature is not built yet) is
        /// listed too, so the picker shows what is stored.
        /// </summary>
        private ComboBox MousePicker(string name, Setting<string> setting)
        {
            var stored = _edit.Get(setting);
            var values = _section.Commands.Visible.Where(c => c.IsAssignable)
                .OrderBy(c => c.Label, StringComparer.CurrentCulture).Select(c => c.Name).ToList();
            if (stored.Length > 0 && !values.Contains(stored)) values.Insert(0, stored);
            values.Insert(0, "");
            var picker = new ComboBox
            {
                Name = name,
                ItemsSource = values.Select(v => v.Length == 0 ? Strings.HotkeysMouseNone : LabelOf(v)).ToList(),
                SelectedIndex = Math.Max(0, values.IndexOf(stored)),
                MinWidth = 260,
                MaxDropDownHeight = 300,
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex >= 0) _edit.Set(setting, values[picker.SelectedIndex]);
            };
            return picker;
        }
    }

    private CommandDispatcher Commands { get; } = commands;

    private HostOs Os { get; } = os;
}
