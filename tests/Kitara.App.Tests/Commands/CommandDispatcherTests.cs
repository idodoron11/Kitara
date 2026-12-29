using Kitara.App.Commands;

namespace Kitara.App.Tests.Commands;

/// <summary>Running <b>Commands</b> by name, and which ones show.</summary>
public sealed class CommandDispatcherTests
{
    [Fact]
    public async Task A_registered_command_is_visible_and_runs_by_name()
    {
        var dispatcher = new CommandDispatcher();
        var runs = 0;
        dispatcher.Register("PlaybackStop", () => runs++);

        Assert.True(dispatcher.IsVisible("PlaybackStop"));
        Assert.True(await dispatcher.RunAsync("PlaybackStop"));
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_command_with_no_handler_is_hidden_and_running_it_does_nothing()
    {
        var dispatcher = new CommandDispatcher();

        Assert.False(dispatcher.IsVisible("PlaybackStop"));
        Assert.False(await dispatcher.RunAsync("PlaybackStop"));
        Assert.Empty(dispatcher.Visible);
    }

    [Fact]
    public async Task An_asynchronous_handler_is_awaited()
    {
        var dispatcher = new CommandDispatcher();
        var done = false;
        dispatcher.Register("FileScanNewMedia", async () =>
        {
            await Task.Yield();
            done = true;
        });

        await dispatcher.RunAsync("FileScanNewMedia");

        Assert.True(done);
    }

    [Fact]
    public void Visible_commands_are_listed_in_catalogue_order()
    {
        var dispatcher = new CommandDispatcher();
        dispatcher.Register("PlaybackStop", () => { });
        dispatcher.Register("EditSelectAll", () => { });

        Assert.Equal(["EditSelectAll", "PlaybackStop"], dispatcher.Visible.Select(c => c.Name));
    }

    [Fact]
    public async Task A_command_that_takes_a_value_runs_with_it_and_is_not_listed()
    {
        var dispatcher = new CommandDispatcher();
        var ran = new List<string>();
        dispatcher.Ran += (_, name) => ran.Add(name);
        Assert.False(dispatcher.Run("PlaybackVolumeGoto", 0.5));
        var level = 0.0;
        dispatcher.RegisterWithValue("PlaybackVolumeGoto", value => level = value);

        Assert.True(dispatcher.Run("PlaybackVolumeGoto", 0.5));
        Assert.Equal(0.5, level);
        Assert.Equal(["PlaybackVolumeGoto"], ran);

        // Without a value there is nothing to run, and a menu has none to give.
        Assert.False(await dispatcher.RunAsync("PlaybackVolumeGoto"));
        Assert.Empty(dispatcher.Visible);
        Assert.Throws<InvalidOperationException>(() => dispatcher.Register("PlaybackVolumeGoto", () => { }));
    }

    [Fact]
    public void Only_catalogue_commands_take_a_handler_and_each_takes_one()
    {
        var dispatcher = new CommandDispatcher();
        dispatcher.Register("PlaybackStop", () => { });

        Assert.Throws<ArgumentException>(() => dispatcher.Register("NoSuchCommand", () => { }));
        Assert.Throws<InvalidOperationException>(() => dispatcher.Register("PlaybackStop", () => { }));
    }

    [Fact]
    public void A_command_for_a_dropped_feature_never_gets_a_handler()
    {
        var dropped = new CommandInfo("ViewDroppedThing", CommandGroup.View, IsAssignable: true, MayBeGlobal: false, IsToggle: false, IsDropped: true);
        var dispatcher = new CommandDispatcher([.. CommandCatalogue.All, dropped]);

        Assert.Throws<InvalidOperationException>(() => dispatcher.Register("ViewDroppedThing", () => { }));
        Assert.False(dispatcher.IsVisible("ViewDroppedThing"));
    }

    [Fact]
    public async Task Each_run_is_reported_with_the_commands_name()
    {
        var dispatcher = new CommandDispatcher();
        dispatcher.Register("PlaybackStop", () => { });
        var ran = new List<string>();
        dispatcher.Ran += (_, name) => ran.Add(name);

        await dispatcher.RunAsync("PlaybackStop");
        await dispatcher.RunAsync("PlaybackPlayPause"); // hidden: not run, not reported

        Assert.Equal(["PlaybackStop"], ran);
    }

    private static readonly CommandInfo TestToggle =
        new("TestToggle", CommandGroup.Player, IsAssignable: true, MayBeGlobal: false, IsToggle: true);

    [Fact]
    public async Task A_toggle_tells_its_state_and_reports_each_change()
    {
        var dispatcher = new CommandDispatcher([.. CommandCatalogue.All, TestToggle]);
        var on = false;
        dispatcher.RegisterToggle("TestToggle", () => on = !on, () => on);
        var changes = new List<string>();
        dispatcher.StateChanged += (_, name) => changes.Add(name);

        Assert.False(dispatcher.IsOn("TestToggle"));
        await dispatcher.RunAsync("TestToggle");
        Assert.True(dispatcher.IsOn("TestToggle"));
        on = false; // changed another way, such as the player bar's own button
        dispatcher.NotifyStateChanged("TestToggle");

        Assert.False(dispatcher.IsOn("TestToggle"));
        Assert.Equal(["TestToggle", "TestToggle"], changes);
    }

    [Fact]
    public void Only_a_toggle_command_has_a_state()
    {
        var dispatcher = new CommandDispatcher([.. CommandCatalogue.All, TestToggle]);
        dispatcher.Register("PlaybackStop", () => { });

        Assert.Throws<InvalidOperationException>(() => dispatcher.RegisterToggle("PlaybackStop", () => { }, () => true));
        Assert.Null(dispatcher.IsOn("PlaybackStop"));
        Assert.Null(dispatcher.IsOn("TestToggle")); // no handler yet
    }
}
