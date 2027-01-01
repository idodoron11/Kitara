namespace Kitara.App.Commands;

/// <summary>
/// Runs <b>Commands</b> by name: the one path from menus, <b>Hotkeys</b>, header-bar buttons and
/// tests. A <b>Command</b> shows (in menus, the Hotkeys list and the button picker) only once a
/// handler is registered for it; running one without a handler does nothing, so a stored
/// <b>Hotkey</b> or button for a feature not built yet stays silent. UI-thread-only.
/// </summary>
public sealed class CommandDispatcher
{
    private readonly IReadOnlyList<CommandInfo> catalogue;
    private readonly Dictionary<string, CommandInfo> byName;
    private readonly Dictionary<string, Func<Task>> handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<bool>> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<double>> valueHandlers = new(StringComparer.Ordinal);

    /// <summary>A dispatcher over the full <see cref="CommandCatalogue"/>.</summary>
    public CommandDispatcher() : this(CommandCatalogue.All)
    {
    }

    /// <summary>A dispatcher over the given catalogue (tests use a catalogue with extra entries).</summary>
    public CommandDispatcher(IReadOnlyList<CommandInfo> catalogue)
    {
        this.catalogue = catalogue;
        byName = catalogue.ToDictionary(c => c.Name, StringComparer.Ordinal);
    }

    /// <summary>Raised after a <b>Command</b> with a handler has been started, with its name.</summary>
    public event EventHandler<string>? Ran;

    /// <summary>
    /// Raised with a toggle <b>Command</b>'s name when its state may have changed: after it runs, and
    /// when its owner calls <see cref="NotifyStateChanged"/>.
    /// </summary>
    public event EventHandler<string>? StateChanged;

    /// <summary>The <b>Commands</b> that have a handler, in catalogue order.</summary>
    public IEnumerable<CommandInfo> Visible => catalogue.Where(c => handlers.ContainsKey(c.Name));

    /// <summary>Whether the named <b>Command</b> has a handler (and so shows).</summary>
    public bool IsVisible(string name) => handlers.ContainsKey(name);

    /// <summary>Registers what the named <b>Command</b> does.</summary>
    public void Register(string name, Action run) => Register(name, () =>
    {
        run();
        return Task.CompletedTask;
    });

    /// <summary>
    /// Registers what the named <b>Command</b> does. A name outside the catalogue, a second handler
    /// for one <b>Command</b>, and a handler for a <b>Dropped</b> feature's <b>Command</b> all throw.
    /// </summary>
    public void Register(string name, Func<Task> run)
    {
        ThrowIfNotRegistrable(name);
        handlers.Add(name, run);
    }

    /// <summary>
    /// Registers what the named <b>Command</b> does with a value, such as the volume to set. It stays
    /// out of menus, the Hotkeys list and the button picker, which have no value to give; what has one
    /// runs it with <see cref="Run(string, double)"/>. Throws as <see cref="Register(string, Func{Task})"/> does.
    /// </summary>
    public void RegisterWithValue(string name, Action<double> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ThrowIfNotRegistrable(name);
        valueHandlers.Add(name, run);
    }

    private void ThrowIfNotRegistrable(string name)
    {
        if (!byName.TryGetValue(name, out var command)) throw new ArgumentException($"There is no command named {name}.", nameof(name));
        if (command.IsDropped) throw new InvalidOperationException($"{name} belongs to a dropped feature, so it never runs.");
        if (handlers.ContainsKey(name) || valueHandlers.ContainsKey(name)) throw new InvalidOperationException($"{name} already has a handler.");
    }

    /// <summary>
    /// Registers what the named toggle <b>Command</b> does and how to read whether it is on now.
    /// Throws as <see cref="Register(string, Func{Task})"/> does, and for a <b>Command</b> that is not a toggle.
    /// </summary>
    public void RegisterToggle(string name, Action run, Func<bool> isOn)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(isOn);
        if (byName.TryGetValue(name, out var command) && !command.IsToggle) throw new InvalidOperationException($"{name} is not a toggle, so it has no state.");
        Register(name, run);
        states[name] = isOn;
    }

    /// <summary>Whether the named toggle <b>Command</b> is on now; null for a <b>Command</b> that has no state (or no handler).</summary>
    public bool? IsOn(string name) => states.TryGetValue(name, out var isOn) ? isOn() : null;

    /// <summary>Tells the buttons that show the named toggle's state that it may have changed.</summary>
    public void NotifyStateChanged(string name) => StateChanged?.Invoke(this, name);

    /// <summary>
    /// Runs a <b>Command</b> that takes a value with <paramref name="value"/>. Returns false, doing
    /// nothing, when it has no handler for one.
    /// </summary>
    public bool Run(string name, double value)
    {
        if (!valueHandlers.TryGetValue(name, out var run)) return false;
        run(value);
        Ran?.Invoke(this, name);
        return true;
    }

    /// <summary>
    /// Runs the named <b>Command</b> and completes when its handler does. Returns false, doing
    /// nothing, when it has no handler.
    /// </summary>
    public async Task<bool> RunAsync(string name)
    {
        if (!handlers.TryGetValue(name, out var run)) return false;
        var running = run();
        Ran?.Invoke(this, name);
        await running;
        if (states.ContainsKey(name)) NotifyStateChanged(name);
        return true;
    }
}
