using System.Text.Json.Serialization;

namespace Kitara.App.Features.Preferences;

/// <summary>The source-generated serialisers of the values the App's own <b>Preferences</b> hold (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(Theme.ThemeMode))]
internal sealed partial class PreferencesJson : JsonSerializerContext;
