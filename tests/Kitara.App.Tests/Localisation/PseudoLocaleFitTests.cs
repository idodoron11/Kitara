using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// Kitara in the pseudo-locale, headless: every string is at least 40 % longer, and none is cut off
/// or runs out of its place. Each window part shown here is checked: the main window, the main
/// menu with every submenu, the quick menu with its theme list, the track list empty and filled,
/// the Preferences dialog with its question on closing, and the header bar's context menus and
/// button editor. Later windows add themselves here.
/// </summary>
public sealed class PseudoLocaleFitTests : PlaybackTestBase
{
    private readonly UiCulture _culture = UiCulture.Use(PseudoLocale.Culture.Name);

    public override void Dispose()
    {
        _culture.Dispose();
        base.Dispose();
    }

    [AvaloniaFact]
    public void The_main_window_with_an_empty_library_fits()
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = Show(viewModel);

        var texts = ShownTexts(window);

        Assert.Contains(texts, t => t.Text == Strings.EmptyLibraryHint);
        AssertFit(texts);
        AssertTranslated(texts);
        window.Close();
    }

    [AvaloniaFact]
    public void The_main_menu_and_every_submenu_fit()
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        // With settings, so View > Import/Export's snapshot items show.
        using var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        // The Title button's menu, as on Windows and Linux. On macOS the main menu is the global menu
        // bar, which the OS draws, so there is no Kitara layout of it to check.
        var window = Show(viewModel, HostOs.Windows, settings);
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TitleButton");
        var menu = (MenuFlyout)button.Flyout!;

        menu.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        var items = menu.Items.OfType<MenuItem>().ToList();
        var checkedMenus = CheckOpenMenu(items);

        Assert.True(checkedMenus >= 6, $"only {checkedMenus} menus were checked"); // the main menu, File, Edit, View, Import/Export, Controls
        menu.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public void The_quick_menu_and_its_theme_list_fit()
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        // With settings, so Theme shows. The Menu button's menu, as on Windows and Linux; macOS has none.
        using var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        var window = Show(viewModel, HostOs.Windows, settings);
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MenuButton");
        var menu = (MenuFlyout)button.Flyout!;

        menu.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        var checkedMenus = CheckOpenMenu([.. menu.Items.OfType<MenuItem>()]);

        Assert.Equal(2, checkedMenus); // the quick menu and Theme
        menu.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_track_list_with_tracks_fits()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        TaggedMedia.Mp3(music, "a.mp3", new TestTags(Title: "A title", Artist: "An artist"));
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = Show(viewModel);
        var list = window.GetVisualDescendants().OfType<TrackListView>().Single();

        await viewModel.TrackList.AddCommand.ExecuteAsync(new[] { music });
        UiWaitUntil(() => list.Rows?.Count == 1, "the track is listed");

        AssertHeadersFit(list);
        var texts = ShownTexts(window);
        Assert.DoesNotContain(texts, t => t.Text == Strings.EmptyLibraryHint);
        AssertFit(texts);
        window.Close();
    }

    [AvaloniaFact]
    public void The_empty_track_list_headers_fit()
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = Show(viewModel);

        AssertHeadersFit(window.GetVisualDescendants().OfType<TrackListView>().Single());
        window.Close();
    }

    [AvaloniaFact]
    public void The_preferences_dialog_and_its_question_on_closing_fit()
    {
        using var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        var languages = Languages.For(PseudoLocale.Culture, pseudoLocaleListed: true);
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var exit = new NoExit();
        MainWindow window = null!;
        window = new MainWindow
        {
            DataContext = viewModel,
            Settings = settings,
            Preferences = new PreferencesDialog(new PreferencesContext(settings, exit), () =>
                [new LanguageSection(languages), new ThemeModeSection(), new FontSection(), new HotkeysSection(window.Commands, window.HostOs), new OnStartupSection(), new NowPlayingSection(window.Commands), new ShuffleSection(), new PlaybackSection(), new ConfirmCloseSection()]),
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        _ = window.Commands.RunAsync("EditPreferences");
        Dispatcher.UIThread.RunJobs();
        var preferences = window.OwnedWindows.OfType<PreferencesWindow>().Single();
        var texts = ShownTexts(preferences);
        AssertFit(texts);
        // Language names are written in each language itself, so they are never translated.
        var picker = preferences.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "LanguagePicker");
        AssertTranslated([.. texts.Where(t => !t.Block.GetVisualAncestors().Contains(picker))]);

        // Layout (1): the theme mode and the base font.
        var tabs = preferences.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Tabs");
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var layoutTexts = ShownTexts(preferences);
        Assert.Contains(layoutTexts, t => t.Block.GetVisualAncestors().OfType<ComboBox>().Any(c => c.Name == "ThemeModePicker"));
        Assert.Contains(layoutTexts, t => t.Block.GetVisualAncestors().OfType<ComboBox>().Any(c => c.Name == "FontFamilyPicker"));
        AssertFit(layoutTexts);
        // Font sizes are numbers, so they have nothing to translate.
        AssertTranslated([.. layoutTexts.Where(t => !t.Block.GetVisualAncestors().OfType<ComboBox>().Any(c => c.Name == "FontSizePicker"))]);

        // Hotkeys: the list, the capture box and its message, and the mouse side buttons.
        tabs.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        var list = preferences.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "HotkeyList");
        var capture = preferences.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "HotkeyCapture");
        capture.Focus();
        preferences.KeyPress(Key.S, HotkeyModifier, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        // A row the list has scrolled half out of view is not cut text, so only whole rows are checked.
        var hotkeyTexts = ShownTexts(preferences).Where(t => !IsScrolledPartlyOutOf(list, t.Block)).ToList();
        Assert.Contains(hotkeyTexts, t => t.Block.GetVisualAncestors().OfType<ListBoxItem>().Any());
        Assert.Contains(hotkeyTexts, t => t.Block.Name == "HotkeyWarning");
        Assert.Contains(hotkeyTexts, t => t.Block.GetVisualAncestors().OfType<ComboBox>().Any(c => c.Name == "MouseXButton2Picker"));
        AssertFit(hotkeyTexts);
        // Keys are written as the OS writes them, so they have nothing to translate.
        var keys = list.Items.OfType<HotkeysSection.Row>().Select(r => r.Hotkey).Append(capture.Text).ToHashSet();
        AssertTranslated([.. hotkeyTexts.Where(t => !keys.Contains(t.Text))]);
        preferences.KeyRelease(Key.S, HotkeyModifier, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();

        // Player and Now Playing, with the note about Queue Next.
        foreach (var tab in new[] { 3, 4 })
        {
            tabs.SelectedIndex = tab;
            Dispatcher.UIThread.RunJobs();
            if (tab == 4) preferences.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "DoubleClickWhenPlaying").SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var pageTexts = ShownTexts(preferences);
            Assert.Contains(pageTexts, t => t.Block.GetVisualAncestors().Any(c => c is RadioButton or CheckBox));
            AssertTranslated([.. pageTexts.Where(t => !t.Block.GetVisualAncestors().OfType<NumericUpDown>().Any())]);
            // A page higher than the dialog scrolls: each of its texts fits when it is scrolled into view.
            foreach (var text in pageTexts)
            {
                text.Block.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                AssertFit([text]);
            }
        }

        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();

        // A change, then Close: the question whether to save.
        picker.SelectedItem = Languages.PseudoLocale;
        Dispatcher.UIThread.RunJobs();
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        var question = preferences.OwnedWindows.OfType<MessageDialog>().Single();
        var questionTexts = ShownTexts(question);
        AssertFit(questionTexts);
        AssertTranslated(questionTexts);

        question.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NoButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.Close();
    }

    [AvaloniaFact]
    public void The_question_about_duplicates_fits()
    {
        var owner = new Window();
        owner.Show();
        _ = MessageDialog.AskYesNoAsync(owner, Message.Format(Strings.DuplicatesQuestion, ("count", 11)), Message.Format(Strings.DuplicatesMore, ("count", 1)), Strings.DoNotAskAgain);
        Dispatcher.UIThread.RunJobs();
        var question = owner.OwnedWindows.OfType<MessageDialog>().Single();

        var texts = ShownTexts(question);
        Assert.Contains(texts, t => t.Text == Strings.DoNotAskAgain);
        AssertFit(texts);
        AssertTranslated(texts);
        question.Close();
        owner.Close();
    }

    [AvaloniaFact]
    public void The_header_bars_menus_and_its_button_editor_fit()
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = Show(viewModel);
        window.Commands.Register("ToolsRipCd", () => { }); // a longer label among the commands

        // The window's context menu, and the header bar's.
        window.ContextMenu!.Open(window);
        Dispatcher.UIThread.RunJobs();
        var windowMenuTexts = ShownTexts(TopLevel.GetTopLevel(window.ContextMenu.Items.OfType<MenuItem>().First())!);
        AssertFit(windowMenuTexts);
        AssertTranslated(windowMenuTexts);
        window.ContextMenu.Close();
        var bar = window.GetVisualDescendants().OfType<Kitara.App.Frame.HeaderBar>().Single();
        bar.ContextMenu!.Open(bar);
        Dispatcher.UIThread.RunJobs();
        var barMenuTexts = ShownTexts(TopLevel.GetTopLevel(bar.ContextMenu.Items.OfType<MenuItem>().First())!);
        AssertFit(barMenuTexts);
        AssertTranslated(barMenuTexts);
        bar.ContextMenu.Close();
        Dispatcher.UIThread.RunJobs();

        // The editor, with a button and a separator added and the button selected.
        _ = window.ConfigureToolbarAsync();
        Dispatcher.UIThread.RunJobs();
        var editor = window.OwnedWindows.OfType<Kitara.App.Features.Toolbar.ToolbarEditorWindow>().Single();
        var picker = editor.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "CommandPicker");
        var add = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddButton");
        picker.SelectedIndex = 0;
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        picker.SelectedItem = picker.Items.OfType<Kitara.App.Features.Toolbar.ToolbarEditorWindow.Choice>().Single(c => c.Command == "ToolsRipCd");
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var list = editor.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ButtonList");
        Assert.Equal(2, list.ItemCount);

        // A row a list has scrolled half out of view is not cut text, so only whole rows are checked.
        var texts = ShownTexts(editor)
            .Where(t => t.Block.GetVisualAncestors().OfType<ListBox>().FirstOrDefault() is not { } inList || !IsScrolledPartlyOutOf(inList, t.Block))
            .ToList();
        Assert.Contains(texts, t => t.Block.GetVisualAncestors().Contains(list));
        AssertFit(texts);
        // Captions are the user's own text (here a start made from the action's label), in the
        // buttons list and the caption box; only the separator's line there is Kitara's.
        var caption = editor.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "CaptionBox");
        AssertTranslated([.. texts.Where(t => !t.Block.GetVisualAncestors().Contains(caption)
            && (!t.Block.GetVisualAncestors().Contains(list) || t.Text == Strings.ToolbarSeparator))]);
        Assert.Contains(texts, t => t.Text == Strings.ToolbarSeparator && t.Block.GetVisualAncestors().Contains(list));
        editor.Close();
        window.Close();
    }

    private static bool IsScrolledPartlyOutOf(ListBox list, TextBlock block)
    {
        if (block.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is not { } item) return false;
        var viewport = list.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        var box = item.TransformToVisual(viewport) is { } transform ? new Rect(item.Bounds.Size).TransformToAABB(transform) : default;
        return !new Rect(viewport.Bounds.Size).Inflate(0.5).Contains(box);
    }

    private static RawInputModifiers HotkeyModifier => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private sealed class NoExit : IApplicationExit
    {
        public void Exit()
        {
        }

        public void Restart()
        {
        }
    }

    private static MainWindow Show(MainWindowViewModel viewModel, HostOs? os = null, ISettingsStore? settings = null)
    {
        var window = settings is null
            ? new MainWindow { HostOs = os ?? Host.Os, DataContext = viewModel }
            : new MainWindow { HostOs = os ?? Host.Os, DataContext = viewModel, Settings = settings };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // Checks the open menu showing these items, then opens each submenu in turn and checks it.
    private static int CheckOpenMenu(IReadOnlyList<MenuItem> items)
    {
        var texts = ShownTexts(items[0].GetVisualAncestors().Last());
        AssertFit(texts);
        AssertTranslated(texts);
        var checkedMenus = 1;
        foreach (var item in items.Where(i => i.ItemCount > 0))
        {
            item.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            checkedMenus += CheckOpenMenu([.. item.Items.OfType<MenuItem>()]);
            item.IsSubMenuOpen = false;
            Dispatcher.UIThread.RunJobs();
        }
        return checkedMenus;
    }

    private sealed record ShownText(TextBlock Block, string Text);

    /// <summary>The text shown under <paramref name="root"/>: every visible text block with text.</summary>
    private static IReadOnlyList<ShownText> ShownTexts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text))
            .Select(t => new ShownText(t, t.Text!))];

    /// <summary>
    /// No text is cut: no line ends in an ellipsis, the text needs no more room than its block has,
    /// and the block lies inside every ancestor that clips and inside its window or popup.
    /// </summary>
    private static void AssertFit(IReadOnlyList<ShownText> texts)
    {
        Assert.NotEmpty(texts);
        Assert.All(texts, shown =>
        {
            var block = shown.Block;
            var layout = block.TextLayout;
            Assert.False(layout.TextLines.Any(line => line.HasCollapsed), $"\"{shown.Text}\" is cut off with an ellipsis");
            Assert.True(layout.WidthIncludingTrailingWhitespace <= block.Bounds.Width + 0.5,
                $"\"{shown.Text}\" needs {layout.WidthIncludingTrailingWhitespace:0.#} px but has {block.Bounds.Width:0.#}");
            Assert.True(layout.Height <= block.Bounds.Height + 0.5,
                $"\"{shown.Text}\" needs {layout.Height:0.#} px of height but has {block.Bounds.Height:0.#}");
            foreach (var ancestor in block.GetVisualAncestors().OfType<Visual>().Where(a => a.ClipToBounds || a.GetVisualParent() is null))
            {
                var box = block.TransformToVisual(ancestor) is { } transform ? new Rect(block.Bounds.Size).TransformToAABB(transform) : default;
                Assert.True(new Rect(ancestor.Bounds.Size).Inflate(0.5).Contains(box),
                    $"\"{shown.Text}\" at {box} runs out of {ancestor.GetType().Name} ({ancestor.Bounds.Size})");
            }
        });
    }

    /// <summary>
    /// Every text but a <b>Hotkey</b>'s (the OS names its keys) and the product name on the
    /// <b>Title button</b> (the same in every language) is in the pseudo-locale, so none is
    /// hard-coded in English.
    /// </summary>
    private static void AssertTranslated(IReadOnlyList<ShownText> texts) =>
        Assert.All(texts.Where(t => t.Block.Name != "PART_InputGestureText" && !IsOnTitleButton(t.Block)), shown =>
            Assert.True(shown.Text.StartsWith('[') && shown.Text.EndsWith(']'), $"\"{shown.Text}\" is not in the pseudo-locale"));

    private static bool IsOnTitleButton(TextBlock block) =>
        block.GetVisualAncestors().OfType<Button>().Any(b => b.Name == "TitleButton");

    /// <summary>Every column header's text fits its cell, between the cell's paddings.</summary>
    private static void AssertHeadersFit(TrackListView list)
    {
        var columns = list.Columns!;
        var typeface = new Typeface(list.GetValue(TextElement.FontFamilyProperty));
        var size = list.GetValue(TextElement.FontSizeProperty);
        Assert.Equal(columns.Count, list.ColumnWidths.Count);
        Assert.All(columns.Select((column, c) => (column.Header, Available: list.ColumnWidths[c] - (2 * list.CellPadding))), header =>
        {
            var needed = new TextLayout(header.Header, typeface, size, Brushes.Black).WidthIncludingTrailingWhitespace;
            Assert.True(needed <= header.Available + 0.5, $"header \"{header.Header}\" needs {needed:0.#} px but its cell has {header.Available:0.#}");
        });
    }
}
