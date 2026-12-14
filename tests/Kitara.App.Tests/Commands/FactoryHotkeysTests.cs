using Avalonia.Input;
using Kitara.App.Commands;
using Kitara.Platform;

namespace Kitara.App.Tests.Commands;

/// <summary>
/// The factory <b>Hotkey</b> table of each OS against the reference build's factory table.
/// </summary>
/// <remarks>
/// <c>default-hotkeys.tsv</c> beside this file is the reference build's factory hotkey set, one
/// binding per row, columns <c>key command global raw_keydata</c>, keys written as the Windows
/// Hotkeys list writes them (Ctrl, Alt, Shift).
/// </remarks>
public sealed class FactoryHotkeysTests
{
    private sealed record Row(string Key, string Command, bool Global);

    private static IReadOnlyList<Row> Table() =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Commands", "default-hotkeys.tsv"))
            .Skip(1)
            .Select(line => line.Split('\t'))
            .Select(cells => new Row(cells[0], cells[1], bool.Parse(cells[2])))];

    private static IEnumerable<Row> Read(IReadOnlyList<HotkeyBinding> bindings) =>
        bindings.Select(b => new Row(b.Hotkey.ToString(), b.Command, b.IsGlobal));

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void Windows_and_Linux_use_the_table_as_listed(HostOs os) =>
        Assert.Equal(Table(), Read(FactoryHotkeys.For(os)));

    [Fact]
    public void MacOS_binds_ctrl_as_cmd_and_leaves_out_the_keys_macOS_reserves()
    {
        var expected = Table()
            .Select(row => row with { Key = row.Key.Replace("Ctrl+", "Cmd+", StringComparison.Ordinal) })
            .Where(row => row.Key is not ("Cmd+Q" or "Cmd+H" or "Cmd+Comma" or "Cmd+W"));

        Assert.Equal(expected, Read(FactoryHotkeys.For(HostOs.MacOS)));
        Assert.DoesNotContain(FactoryHotkeys.For(HostOs.MacOS), b => b.Command == "FileCloseTab"); // Ctrl+W would be Cmd+W
    }

    [Theory]
    [InlineData("Ctrl+P", Key.P, KeyModifiers.Control)]
    [InlineData("Cmd+P", Key.P, KeyModifiers.Meta)]
    [InlineData("Insert", Key.Insert, KeyModifiers.None)]
    [InlineData("Shift+Enter", Key.Enter, KeyModifiers.Shift)]
    [InlineData("Alt+NumPadMinus", Key.Subtract, KeyModifiers.Alt)]
    [InlineData("Alt+NumPadPlus", Key.Add, KeyModifiers.Alt)]
    [InlineData("Alt+Minus", Key.OemMinus, KeyModifiers.Alt)]
    [InlineData("Ctrl+Alt+3", Key.D3, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData("Ctrl+Alt+Up", Key.Up, KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData("Ctrl+Shift+Enter", Key.Enter, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData("MediaPlayPause", Key.MediaPlayPause, KeyModifiers.None)]
    [InlineData("F11", Key.F11, KeyModifiers.None)]
    public void Key_names_read_as_the_keys_they_name(string text, Key key, KeyModifiers modifiers)
    {
        var hotkey = Hotkey.Parse(text);

        Assert.Equal(new Hotkey(key, modifiers), hotkey);
        Assert.Equal(text, hotkey.ToString());
    }

    [Fact]
    public void The_mouse_side_buttons_read_as_mouse_buttons()
    {
        Assert.Equal(MouseButton.XButton1, Hotkey.Parse("MouseXButton1").Mouse);
        Assert.Equal(MouseButton.XButton2, Hotkey.Parse("MouseXButton2").Mouse);
        Assert.Null(Hotkey.Parse("MouseXButton1").ToKeyGesture());
    }

    [Theory]
    [InlineData(HostOs.Windows, Key.P, KeyModifiers.Control, "PlaybackPlayPause")]
    [InlineData(HostOs.Windows, Key.S, KeyModifiers.Control, "PlaybackStop")]
    [InlineData(HostOs.Windows, Key.O, KeyModifiers.Control, "EditPreferences")]
    [InlineData(HostOs.Windows, Key.Insert, KeyModifiers.None, "FileScanNewMedia")]
    [InlineData(HostOs.MacOS, Key.P, KeyModifiers.Meta, "PlaybackPlayPause")]
    [InlineData(HostOs.MacOS, Key.S, KeyModifiers.Meta, "PlaybackStop")]
    [InlineData(HostOs.MacOS, Key.O, KeyModifiers.Meta, "EditPreferences")]
    public void The_factory_keys_that_carry_over_habits(HostOs os, Key key, KeyModifiers modifiers, string command) =>
        Assert.Equal(command, FactoryHotkeys.For(os).Single(b => b.Hotkey == new Hotkey(key, modifiers)).Command);

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    [InlineData(HostOs.Linux)]
    public void Space_has_no_binding_and_every_bound_command_is_in_the_catalogue(HostOs os)
    {
        var bindings = FactoryHotkeys.For(os);

        Assert.DoesNotContain(bindings, b => b.Hotkey.Key == Key.Space);
        Assert.All(bindings, b => Assert.NotNull(CommandCatalogue.Find(b.Command)));
    }
}
