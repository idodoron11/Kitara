using System.Text.Json.Nodes;
using Kitara.Audio.Tests;

namespace Kitara.Settings.Tests;

/// <summary>A temporary settings folder, a fake clock and a logger that keeps what the store logs.</summary>
public abstract class SettingsTestBase : IDisposable
{
    protected readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-settings-" + Guid.NewGuid().ToString("N"));
    protected readonly FakeTime _time = new();
    protected readonly ListLogger<SettingsStore> _log = new();

    protected SettingsStore Open(SettingsSchema? schema = null) =>
        SettingsStore.Open(_folder, _log, _time, schema);

    protected string PreferencesFile => Path.Combine(_folder, SettingsStore.PreferencesFileName);

    protected string UiStateFile => Path.Combine(_folder, SettingsStore.UiStateFileName);

    protected static JsonObject ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }
}
