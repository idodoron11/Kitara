using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Kitara.App.Commands;
using Kitara.App.Localisation;

namespace Kitara.App.Frame;

/// <summary>
/// The header bar: the dark bar at the top of the main window holding, at its left, the <b>Menu
/// button</b> and the <b>Title button</b> (Windows and Linux) and then the user's command buttons.
/// On Windows it is the caption row, under Avalonia's drawn minimise, maximise and close buttons; on
/// Linux it sits under the window manager's title bar; on macOS it sits under the native title bar,
/// with neither menu control (the <b>Main menu</b> is the global menu bar), and the window hides it
/// while it has nothing to show (<see cref="HasContent"/>). A button whose
/// <b>Command</b> has no handler is not shown; a toggle <b>Command</b>'s button shows its "on"
/// caption while the toggle is on. Its context menu opens the button editor. Dragging its empty part moves the window; double-clicking it maximises or restores.
/// </summary>
public sealed class HeaderBar : Border
{
    private readonly CommandDispatcher _commands;
    private readonly StackPanel _buttons = new() { Name = "HeaderButtons", Orientation = Orientation.Horizontal };
    private readonly bool _hasMenuControls;
    private IReadOnlyList<HeaderButton> _list = [];

    /// <param name="commands">The <b>Commands</b> the buttons run and whose handlers decide which buttons show.</param>
    /// <param name="menuControls">The menu controls at the bar's left, in order; none on macOS.</param>
    public HeaderBar(CommandDispatcher commands, params IReadOnlyList<Control> menuControls)
    {
        ArgumentNullException.ThrowIfNull(commands);
        _commands = commands;
        Name = "HeaderBar";
        _hasMenuControls = menuControls.Count > 0;
        var dock = new DockPanel { LastChildFill = false };
        dock.Children.AddRange(menuControls);
        dock.Children.Add(_buttons);
        // With no menu button before them, the buttons start where its bars would.
        if (!_hasMenuControls) _buttons.Bind(MarginProperty, this.GetResourceObservable(FrameMetrics.HeaderButtonsInsetKey));
        Child = dock;
        Bind(BackgroundProperty, this.GetResourceObservable("K.Caption"));
        Bind(HeightProperty, this.GetResourceObservable(FrameMetrics.CaptionHeightKey));

        var configure = new MenuItem { Name = "ConfigureToolbarItem", Header = Strings.ConfigureToolbar };
        configure.Click += (_, _) => ConfigureRequested?.Invoke(this, EventArgs.Empty);
        ContextMenu = new ContextMenu { Items = { configure } };
    }

    /// <summary>Raised when the user asks to configure the buttons (the context menu's "Configure Toolbar…").</summary>
    public event EventHandler? ConfigureRequested;

    /// <summary>Raised when the shown buttons were built again, so <see cref="HasContent"/> may have changed.</summary>
    public event EventHandler? ContentChanged;

    /// <summary>Whether the bar has anything to use: a menu control or a command button. Separators alone do not count.</summary>
    public bool HasContent => _hasMenuControls || _buttons.Children.OfType<Button>().Any();

    /// <summary>The buttons, in order, as stored; those whose <b>Command</b> has no handler are kept but not shown.</summary>
    public IReadOnlyList<HeaderButton> Buttons
    {
        get => _list;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _list = value;
            Rebuild();
        }
    }

    /// <summary>Shows the buttons again, for when <b>Commands</b> have gained handlers since.</summary>
    public void Rebuild()
    {
        _buttons.Children.Clear();
        foreach (var entry in _list.Where(b => _commands.IsVisible(b.Command)))
        {
            _buttons.Children.Add(entry.IsSeparator ? new Border { Classes = { "headerSeparator" } } : MakeButton(entry));
        }
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private Button MakeButton(HeaderButton entry)
    {
        var button = new Button { Classes = { "headerButton" }, Tag = entry, Content = entry.CaptionFor(_commands.IsOn(entry.Command) == true) };
        button.Click += (_, _) => _ = _commands.RunAsync(entry.Command);
        return button;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _commands.StateChanged += OnStateChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _commands.StateChanged -= OnStateChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnStateChanged(object? sender, string command)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnStateChanged(sender, command));
            return;
        }
        var on = _commands.IsOn(command) == true;
        foreach (var button in _buttons.Children.OfType<Button>())
        {
            if (button.Tag is HeaderButton entry && entry.Command == command) button.Content = entry.CaptionFor(on);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled) return; // a button's press
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            window.BeginMoveDrag(e);
        }
    }
}
