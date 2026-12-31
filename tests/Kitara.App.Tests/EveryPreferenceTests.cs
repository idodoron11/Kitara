using System.Globalization;
using System.Reflection;
using Kitara.App.Commands;
using Kitara.App.Features.Equaliser;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>Every <b>Preference</b> that Kitara declares, found in its code, so a new one is in here by itself.</summary>
public sealed class EveryPreferenceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("kitara-preferences-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static IReadOnlyList<Type> Types { get; } = [.. typeof(App).Assembly.GetTypes().Where(type => !type.ContainsGenericParameters)];

    private static IReadOnlyList<Setting> Declared { get; } =
    [
        .. Types.SelectMany(type => type.GetFields(BindingFlags.Static | Own))
            .Where(field => field.FieldType.IsAssignableTo(typeof(Setting)))
            .Select(field => (Setting)field.GetValue(null)!)
            .Append(Languages.For(CultureInfo.InvariantCulture, pseudoLocaleListed: false).Setting) // whose Default depends on the OS, so it is no static field
            .Where(setting => setting.Scope == SettingScope.Preferences).Distinct(),
    ];

    public static TheoryData<string> Ids => [.. Declared.Select(setting => setting.Id)];

    [Fact]
    public void None_is_declared_where_this_does_not_look()
    {
        Type[] known = [typeof(Languages), typeof(RememberedPlacement)]; // the second is given one that is found as a static field, and is UI state
        Assert.Equal(known.OrderBy(type => type.Name), Types.Where(type => type.GetProperties(BindingFlags.Instance | Own).Any(property => property.PropertyType.IsAssignableTo(typeof(Setting)))).OrderBy(type => type.Name));
        var ids = Declared.Select(setting => setting.Id).ToHashSet();
        Assert.Superset(new HashSet<string> { "player.volume", "player.crossfade", "player.equaliser.manual", "player.output.device", "general.language", "hotkeys.keys" }, ids);
        Assert.Equal(Declared.Count, ids.Count); // no two are kept under one ID
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void It_is_there_again_after_a_save_and_a_restart(string id)
    {
        var setting = Declared.Single(each => each.Id == id);
        GetType().GetMethod(nameof(SaveAndReopen), BindingFlags.NonPublic | BindingFlags.Instance)!
            .MakeGenericMethod(setting.GetType().GetGenericArguments()).Invoke(this, BindingFlags.DoNotWrapExceptions, null, [setting], null);
    }

    private void SaveAndReopen<T>(Setting<T> setting)
    {
        var value = (T)Another(typeof(T), setting.Default);
        using (var store = Open())
        {
            Assert.Equivalent(setting.Default, store.Get(setting), strict: true);
            store.Set(setting, value);
        }

        using var again = Open();
        Assert.Empty(again.Recoveries);
        Assert.Equivalent(value, again.Get(setting), strict: true);
    }

    private SettingsStore Open() => SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);

    /// <summary>A value that isn't the <b>Default</b>.</summary>
    private static object Another(Type type, object? @default) => @default switch
    {
        bool on => !on,
        int number => number + 48000,
        double number => number + 1.25,
        Enum value => Enum.GetValues(type).Cast<Enum>().First(other => !other.Equals(value)),
        _ when type == typeof(string) => @default + "Götterdämmerung \"2\"",
        _ when type == typeof(AudioDevice) => new AudioDevice("{0.0.0}.{é}", "Lautsprecher (USB)"),
        _ when type == typeof(ManualCurve) => new ManualCurve(-3.5, [1, -2.5, 0, 4, 5, 6, 7, 8, 9, 12]),
        _ when type == typeof(IReadOnlyList<StoredHotkey>) => (IReadOnlyList<StoredHotkey>)[new StoredHotkey("playback.next", "Ctrl+N", true), new StoredHotkey("playback.stop", null, false)],
        _ when type == typeof(IReadOnlyList<HeaderButton>) => (IReadOnlyList<HeaderButton>)[new HeaderButton("playback.next", "Next", "On")],
        _ => throw new NotSupportedException($"Add another value than the Default of a Preference of type {type}."),
    };
}
