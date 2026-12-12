using System.Text.Json.Nodes;

namespace Kitara.Settings;

/// <summary>
/// One step of a settings file's format: rewrites the raw JSON of a file at
/// <see cref="FromVersion"/> into the next version's shape, before any value is read from it.
/// </summary>
/// <param name="FromVersion">The <c>schemaVersion</c> the step starts from; it leaves the file at the next one.</param>
/// <param name="Apply">Rewrites the file's root object in place.</param>
public sealed record SettingsMigration(int FromVersion, Action<JsonObject> Apply);

/// <summary>A settings file's current <c>schemaVersion</c> and the ordered steps that bring older files up to it.</summary>
public sealed record SettingsFileSchema(int Version, IReadOnlyList<SettingsMigration> Migrations);

/// <summary>The format of both settings files.</summary>
/// <param name="Preferences">The preferences file's format.</param>
/// <param name="UiState">The <b>UI state</b> file's format.</param>
public sealed record SettingsSchema(SettingsFileSchema Preferences, SettingsFileSchema UiState)
{
    /// <summary>Kitara's formats: both files at version 1, which has no older version to migrate from.</summary>
    public static SettingsSchema Current { get; } = new(new SettingsFileSchema(1, []), new SettingsFileSchema(1, []));
}
