using System.Text.Json.Serialization;

namespace Kitara.App.Features.Preferences;

/// <summary>The source-generated serialisers of the values the App's own <b>Preferences</b> hold (no reflection).</summary>
[JsonSerializable(typeof(string))]
internal sealed partial class PreferencesJson : JsonSerializerContext;
