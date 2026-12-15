using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oesis.Core;

/// <summary>
/// How the three records the app saves as JSON files are written and read.
///
/// The compiler generates this code at build time (a System.Text.Json source generator), so
/// nothing is looked up by reflection while the app runs. That is what lets the app be
/// compiled to a native executable (see packaging/package.py --native), where reflection over
/// a type's properties is not available.
///
/// To save another record as JSON: add a [JsonSerializable] line for it here and pass
/// StoredJson.Default.TheRecord to JsonSerializer.
/// </summary>
[JsonSerializable(typeof(PosturePolicy))]
[JsonSerializable(typeof(SystemCveMappings))]
[JsonSerializable(typeof(OsScanReplies))]
internal sealed partial class StoredJson : JsonSerializerContext
{
    /// <summary>The same, written with line breaks and indentation: for files people edit.</summary>
    public static StoredJson Indented { get; } = new(new JsonSerializerOptions { WriteIndented = true });
}
