namespace Kitara.Settings.Tests;

/// <summary>Saving the <b>Preferences</b> to a snapshot file, loading one, and undoing the load.</summary>
public sealed class SettingsSnapshotTests : SettingsTestBase
{
    // Inside the test's temporary folder, so it is cleaned up with it.
    private string SnapshotFile => Path.Combine(_folder, "snapshots", "my settings.json");

    public SettingsSnapshotTests() => Directory.CreateDirectory(Path.GetDirectoryName(SnapshotFile)!);

    [Fact]
    public void A_loaded_snapshot_brings_back_the_preferences_it_was_saved_with()
    {
        using var store = Open();
        store.Set(TestSettings.Volume, 40);
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.Volume, 70);
        var changes = new List<SettingsChange>();
        store.Changed += (_, change) => changes.Add(change);

        var loaded = store.LoadSnapshot(SnapshotFile);

        Assert.Equal(40, store.Get(TestSettings.Volume));
        Assert.Equal(["player.volume"], loaded.ChangedIds);
        Assert.False(loaded.RequiresRestart);
        Assert.Equal(loaded, Assert.Single(changes));
    }

    [Fact]
    public void A_snapshot_holds_no_ui_state_and_loading_one_leaves_ui_state_alone()
    {
        using var store = Open();
        store.Set(TestSettings.SplitterWidth, 300);
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.SplitterWidth, 500);

        var loaded = store.LoadSnapshot(SnapshotFile);

        Assert.Empty(loaded.ChangedIds);
        Assert.Equal(500, store.Get(TestSettings.SplitterWidth));
    }

    [Fact]
    public void A_preference_the_snapshot_does_not_hold_goes_back_to_its_default()
    {
        using var store = Open();
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.Volume, 40);

        store.LoadSnapshot(SnapshotFile);

        Assert.Equal(100, store.Get(TestSettings.Volume));
    }

    [Fact]
    public void A_load_that_changes_a_restart_setting_says_a_restart_is_needed()
    {
        using var store = Open();
        store.Set(TestSettings.Language, "de");
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.Language, "en");

        var loaded = store.LoadSnapshot(SnapshotFile);

        Assert.Equal(["general.language"], loaded.ChangedIds);
        Assert.True(loaded.RequiresRestart);
    }

    [Fact]
    public void Undoing_a_load_brings_back_the_preferences_it_replaced_once()
    {
        using var store = Open();
        store.Set(TestSettings.Volume, 40);
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.Volume, 70);
        Assert.False(store.CanUndoSnapshotLoad);
        store.LoadSnapshot(SnapshotFile);
        Assert.True(store.CanUndoSnapshotLoad);
        var changes = new List<SettingsChange>();
        store.Changed += (_, change) => changes.Add(change);

        var undone = store.UndoSnapshotLoad();

        Assert.Equal(70, store.Get(TestSettings.Volume));
        Assert.Equal(["player.volume"], undone.ChangedIds);
        Assert.Equal(undone, Assert.Single(changes));
        Assert.False(store.CanUndoSnapshotLoad);
        Assert.Throws<InvalidOperationException>(() => store.UndoSnapshotLoad());
    }

    [Fact]
    public void Undo_keeps_preferences_changed_before_the_load_but_not_yet_saved()
    {
        using var store = Open();
        store.SaveSnapshot(SnapshotFile);
        store.Set(TestSettings.Volume, 70); // still waiting for the save pause

        store.LoadSnapshot(SnapshotFile);
        store.UndoSnapshotLoad();

        Assert.Equal(70, store.Get(TestSettings.Volume));
    }

    [Fact]
    public void A_load_is_saved_and_can_still_be_undone_after_a_restart()
    {
        using (var store = Open())
        {
            store.Set(TestSettings.Volume, 40);
            store.SaveSnapshot(SnapshotFile);
            store.Set(TestSettings.Volume, 70);
            store.LoadSnapshot(SnapshotFile);
        }

        using (var reopened = Open())
        {
            Assert.Equal(40, reopened.Get(TestSettings.Volume));
            Assert.True(reopened.CanUndoSnapshotLoad);
            reopened.UndoSnapshotLoad();
        }

        using var again = Open();
        Assert.Equal(70, again.Get(TestSettings.Volume));
        Assert.False(again.CanUndoSnapshotLoad);
    }

    [Fact]
    public void A_file_that_is_not_a_snapshot_is_refused_and_changes_nothing()
    {
        using var store = Open();
        store.Set(TestSettings.Volume, 70);
        File.WriteAllText(SnapshotFile, "not settings");
        var changes = new List<SettingsChange>();
        store.Changed += (_, change) => changes.Add(change);

        Assert.Throws<InvalidDataException>(() => store.LoadSnapshot(SnapshotFile));
        Assert.Throws<InvalidDataException>(() => store.LoadSnapshot(Path.Combine(_folder, "missing.json")));

        Assert.Equal(70, store.Get(TestSettings.Volume));
        Assert.Empty(changes);
        Assert.False(store.CanUndoSnapshotLoad);
    }

    [Fact]
    public void Keys_this_build_does_not_know_travel_with_the_snapshot()
    {
        File.WriteAllText(SnapshotFile, """{ "schemaVersion": 1, "player.volume": 40, "future.setting": [1, 2] }""");
        using (var store = Open())
        {
            store.LoadSnapshot(SnapshotFile);
            Assert.Equal(40, store.Get(TestSettings.Volume));
            store.SaveSnapshot(SnapshotFile + ".copy");
        }

        Assert.Equal("[1,2]", ReadJson(SnapshotFile + ".copy")["future.setting"]!.ToJsonString());
    }
}
