namespace Kitara.Settings.Tests;

/// <summary>Changing settings through an edit copy, as the Preferences dialog does.</summary>
public sealed class SettingsEditTests : SettingsTestBase
{
    [Fact]
    public void An_edit_that_is_never_committed_changes_nothing()
    {
        using (var store = Open())
        {
            var changes = new List<SettingsChange>();
            store.Changed += (_, change) => changes.Add(change);

            var edit = store.BeginEdit();
            edit.Set(TestSettings.Volume, 40);

            Assert.Equal(40, edit.Get(TestSettings.Volume));
            Assert.True(edit.HasChanges);
            Assert.Equal(100, store.Get(TestSettings.Volume));
            Assert.Empty(changes);
        }

        using var reopened = Open();
        Assert.Equal(100, reopened.Get(TestSettings.Volume));
    }

    [Fact]
    public void A_commit_raises_one_change_listing_the_changed_ids_and_whether_a_restart_is_needed()
    {
        using var store = Open();
        var changes = new List<SettingsChange>();
        store.Changed += (_, change) => changes.Add(change);

        var edit = store.BeginEdit();
        edit.Set(TestSettings.Volume, 40);
        edit.Set(TestSettings.Language, "de");
        edit.Set(TestSettings.SplitterWidth, 240); // its Default already: not a change
        edit.Commit();

        var change = Assert.Single(changes);
        Assert.Equal(["player.volume", "general.language"], change.ChangedIds);
        Assert.True(change.RequiresRestart);
        Assert.Equal(40, store.Get(TestSettings.Volume));
        Assert.Equal("de", store.Get(TestSettings.Language));
        Assert.False(edit.HasChanges);
    }

    [Fact]
    public void An_edit_says_whether_its_changes_need_a_restart_before_it_is_committed()
    {
        using var store = Open();
        var edit = store.BeginEdit();

        edit.Set(TestSettings.Volume, 40);
        Assert.False(edit.RequiresRestart);

        edit.Set(TestSettings.Language, "de");
        Assert.True(edit.RequiresRestart);

        edit.Set(TestSettings.Language, "en"); // back to the store's value: no longer a change
        Assert.False(edit.RequiresRestart);

        edit.Set(TestSettings.Language, "de");
        edit.Commit();
        Assert.False(edit.RequiresRestart);
    }

    [Fact]
    public void A_commit_of_changes_that_need_no_restart_says_so()
    {
        using var store = Open();
        SettingsChange? raised = null;
        store.Changed += (_, change) => raised = change;

        store.Set(TestSettings.Volume, 40);

        Assert.Equal(new[] { "player.volume" }, raised?.ChangedIds);
        Assert.False(raised!.RequiresRestart);
    }

    [Fact]
    public void A_commit_that_changes_nothing_raises_no_change()
    {
        using var store = Open();
        store.Set(TestSettings.Volume, 40);
        var changes = new List<SettingsChange>();
        store.Changed += (_, change) => changes.Add(change);

        var edit = store.BeginEdit();
        edit.Set(TestSettings.Volume, 40);
        Assert.False(edit.HasChanges);
        edit.Commit();

        Assert.Empty(changes);
    }
}
