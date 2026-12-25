using System.Text.Json.Serialization;

namespace Kitara.App.Theme;

/// <summary>The source-generated serialisers of the <b>Theme</b> and font settings (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(ThemeMode))]
internal sealed partial class ThemeJson : JsonSerializerContext;
