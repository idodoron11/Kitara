using Avalonia.Input;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// One stored change to the default <b>Hotkeys</b>: the <b>Command</b>'s name, its key in the
/// readable text form (<see cref="Hotkey.ToString"/>; null when the user took its default key
/// away), and whether the key is global.
/// </summary>
public sealed record StoredHotkey(string Command, string? Key, bool Global);

/// <summary>
/// The keyboard <b>Hotkeys</b> in effect: an OS's default table with the user's stored changes.
/// Each <b>Command</b> has at most one key and each key one <b>Command</b>. Changes give a new
/// table; <see cref="Differences"/> is what to store, by <b>Command</b> name and only where the
/// table differs from the default one, so later changes to the default keys still arrive.
/// </summary>
public sealed class HotkeyTable
{
    private readonly IReadOnlyList<HotkeyBinding> _defaults;
    private readonly IReadOnlyList<StoredHotkey> _unreadable;

    private HotkeyTable(IReadOnlyList<HotkeyBinding> defaults, IReadOnlyList<HotkeyBinding> bindings, IReadOnlyList<StoredHotkey> unreadable)
    {
        _defaults = defaults;
        Bindings = bindings;
        _unreadable = unreadable;
    }

    /// <summary>
    /// The default table of <paramref name="os"/> with the <paramref name="stored"/> changes. A stored
    /// key takes its gesture from any default binding that has it. A stored entry whose key this
    /// build cannot read changes nothing, and is kept in <see cref="Differences"/>.
    /// </summary>
    public static HotkeyTable Read(HostOs os, IReadOnlyList<StoredHotkey> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        IReadOnlyList<HotkeyBinding> defaults = [.. DefaultHotkeys.For(os).Where(b => b.Hotkey.Mouse == MouseButton.None)];
        var bindings = defaults.ToList();
        var unreadable = new List<StoredHotkey>();
        foreach (var entry in stored)
        {
            Hotkey? key = null;
            if (entry.Key is not null)
            {
                if (TryParseKey(entry.Key) is not { } parsed)
                {
                    unreadable.Add(entry);
                    continue;
                }
                key = parsed;
            }
            Put(bindings, entry.Command, key, entry.Global);
        }
        return new HotkeyTable(defaults, bindings, unreadable);
    }

    /// <summary>The keys in effect: the default order, then the user's keys in the order they were made.</summary>
    public IReadOnlyList<HotkeyBinding> Bindings { get; }

    /// <summary>What to store: each <b>Command</b> whose key or global flag differs from the default table's, by name.</summary>
    public IReadOnlyList<StoredHotkey> Differences
    {
        get
        {
            var commands = _defaults.Select(b => b.Command).Concat(Bindings.Select(b => b.Command)).Distinct(StringComparer.Ordinal);
            var differences = new List<StoredHotkey>();
            foreach (var command in commands)
            {
                var original = _defaults.FirstOrDefault(b => b.Command == command);
                var current = Bindings.FirstOrDefault(b => b.Command == command);
                if (original == current) continue;
                differences.Add(new StoredHotkey(command, current?.Hotkey.ToString(), current?.IsGlobal ?? original!.IsGlobal));
            }
            differences.AddRange(_unreadable.Where(u => !differences.Any(d => d.Command == u.Command)));
            return differences;
        }
    }

    /// <summary>The <b>Command</b>'s key, or null when it has none.</summary>
    public Hotkey? KeyOf(string command) => Bindings.FirstOrDefault(b => b.Command == command)?.Hotkey;

    /// <summary>The binding that holds <paramref name="key"/>, or null when the key is free.</summary>
    public HotkeyBinding? HolderOf(Hotkey key) => Bindings.FirstOrDefault(b => b.Hotkey == key);

    /// <summary>
    /// Gives <paramref name="command"/> the key <paramref name="key"/>: it replaces the
    /// <b>Command</b>'s old key, and a <b>Command</b> that held the key loses it. The global flag stays
    /// the <b>Command</b>'s own.
    /// </summary>
    public HotkeyTable Assign(string command, Hotkey key) => With(command, key);

    /// <summary>Takes the <b>Command</b>'s key away.</summary>
    public HotkeyTable Delete(string command) => With(command, null);

    private HotkeyTable With(string command, Hotkey? key)
    {
        ArgumentNullException.ThrowIfNull(command);
        var global = Bindings.FirstOrDefault(b => b.Command == command)?.IsGlobal
            ?? _defaults.FirstOrDefault(b => b.Command == command)?.IsGlobal
            ?? _unreadable.FirstOrDefault(u => u.Command == command)?.Global
            ?? false;
        var bindings = Bindings.ToList();
        Put(bindings, command, key, global);
        return new HotkeyTable(_defaults, bindings, [.. _unreadable.Where(u => u.Command != command)]);
    }

    private static void Put(List<HotkeyBinding> bindings, string command, Hotkey? key, bool global)
    {
        bindings.RemoveAll(b => b.Command == command || (key is { } taken && b.Hotkey == taken));
        if (key is { } given) bindings.Add(new HotkeyBinding(given, command, global));
    }

    private static Hotkey? TryParseKey(string text)
    {
        try
        {
            var key = Hotkey.Parse(text);
            return key.Mouse == MouseButton.None && key.Key != Key.None ? key : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
