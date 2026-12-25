using Avalonia.Input;
using Kitara.App.Commands;
using Kitara.Platform;

namespace Kitara.App.Tests.Commands;

/// <summary>
/// The <b>Hotkeys</b> in effect: an OS's default table with the user's changes, which are stored by
/// <b>Command</b> name as differences from that table only.
/// </summary>
public sealed class HotkeyTableTests
{
    private static readonly Hotkey CtrlP = Hotkey.Parse("Ctrl+P");
    private static readonly Hotkey CtrlS = Hotkey.Parse("Ctrl+S");
    private static readonly Hotkey CtrlShiftP = Hotkey.Parse("Ctrl+Shift+P");

    private static HotkeyTable Defaults(HostOs os = HostOs.Windows) => HotkeyTable.Read(os, []);

    [Fact]
    public void With_nothing_stored_it_is_the_default_keyboard_table_and_stores_nothing()
    {
        var table = Defaults();

        Assert.Equal(DefaultHotkeys.For(HostOs.Windows).Where(b => b.Hotkey.Mouse == MouseButton.None), table.Bindings);
        Assert.Empty(table.Differences);
    }

    [Fact]
    public void A_new_key_replaces_the_commands_old_key_and_is_stored_by_name()
    {
        var table = Defaults().Assign("PlaybackPlayPause", CtrlShiftP);

        Assert.Equal(CtrlShiftP, table.KeyOf("PlaybackPlayPause"));
        Assert.Null(table.HolderOf(CtrlP));
        Assert.Equal([new StoredHotkey("PlaybackPlayPause", "Ctrl+Shift+P", false)], table.Differences);
    }

    [Fact]
    public void A_key_another_command_holds_moves_and_that_command_is_stored_without_a_key()
    {
        var table = Defaults().Assign("PlaybackStop", CtrlP);

        Assert.Equal("PlaybackStop", table.HolderOf(CtrlP)?.Command);
        Assert.Null(table.KeyOf("PlaybackPlayPause"));
        Assert.Null(table.HolderOf(CtrlS));
        Assert.Equal(
            [new StoredHotkey("PlaybackPlayPause", null, false), new StoredHotkey("PlaybackStop", "Ctrl+P", false)],
            table.Differences.OrderBy(d => d.Command, StringComparer.Ordinal));
    }

    [Fact]
    public void Deleting_a_default_key_is_stored_and_putting_it_back_stores_nothing()
    {
        var deleted = Defaults().Delete("PlaybackStop");
        Assert.Null(deleted.KeyOf("PlaybackStop"));
        Assert.Equal([new StoredHotkey("PlaybackStop", null, false)], deleted.Differences);

        Assert.Empty(deleted.Assign("PlaybackStop", CtrlS).Differences);
    }

    [Fact]
    public void Stored_changes_read_back_as_they_were_made()
    {
        var made = Defaults().Assign("PlaybackStop", CtrlP).Assign("FileOpenUrl", Hotkey.Parse("Alt+O"));

        var read = HotkeyTable.Read(HostOs.Windows, made.Differences);

        Assert.Equal(made.Bindings.OrderBy(b => b.Command, StringComparer.Ordinal), read.Bindings.OrderBy(b => b.Command, StringComparer.Ordinal));
    }

    [Fact]
    public void The_global_flag_is_kept_through_a_new_key_and_a_read()
    {
        var table = HotkeyTable.Read(HostOs.Windows, [new StoredHotkey("PlaybackStop", "Ctrl+Shift+S", true)]);
        Assert.True(table.HolderOf(Hotkey.Parse("Ctrl+Shift+S"))?.IsGlobal);

        var moved = table.Assign("PlaybackStop", Hotkey.Parse("Ctrl+Alt+S")).Assign("PlaybackPlayPause", CtrlShiftP);

        Assert.True(moved.HolderOf(Hotkey.Parse("Ctrl+Alt+S"))?.IsGlobal);
        Assert.Contains(new StoredHotkey("PlaybackStop", "Ctrl+Alt+S", true), moved.Differences);
        // A default global key stays global, and is not stored while it is unchanged.
        Assert.True(moved.HolderOf(Hotkey.Parse("Alt+J"))?.IsGlobal);
        Assert.DoesNotContain(moved.Differences, d => d.Command == "ViewJumpList");
    }

    [Fact]
    public void A_stored_key_wins_over_a_default_key_on_the_same_gesture()
    {
        var table = HotkeyTable.Read(HostOs.Windows, [new StoredHotkey("PlaybackStop", "Ctrl+P", false)]);

        Assert.Equal("PlaybackStop", table.HolderOf(CtrlP)?.Command);
        Assert.Single(table.Bindings, b => b.Hotkey == CtrlP);
    }

    [Fact]
    public void Stored_entries_this_build_cannot_read_are_kept_and_change_nothing()
    {
        StoredHotkey[] stored = [new("PlaybackStop", "Ctrl+NoSuchKey", false), new("SomeLaterCommand", "Ctrl+Shift+K", false)];
        var table = HotkeyTable.Read(HostOs.Windows, stored);

        Assert.Equal(CtrlS, table.KeyOf("PlaybackStop"));
        Assert.Equal("SomeLaterCommand", table.HolderOf(Hotkey.Parse("Ctrl+Shift+K"))?.Command);
        var changed = table.Assign("PlaybackPlayPause", CtrlShiftP);
        Assert.Contains(stored[0], changed.Differences);
        Assert.Contains(stored[1], changed.Differences);
    }

    [Fact]
    public void On_macOS_the_differences_are_from_the_macOS_table()
    {
        var table = Defaults(HostOs.MacOS);
        Assert.Equal(Hotkey.Parse("Cmd+P"), table.KeyOf("PlaybackPlayPause"));

        Assert.Empty(table.Assign("PlaybackPlayPause", Hotkey.Parse("Cmd+P")).Differences);
        Assert.Equal([new StoredHotkey("PlaybackPlayPause", "Ctrl+P", false)], table.Assign("PlaybackPlayPause", CtrlP).Differences);
    }
}
