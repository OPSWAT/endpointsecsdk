using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>
/// One round trip to the SDK: what was sent, what came back, and where in this
/// source tree the call was made. The demo app shows these in its "SDK calls" panel.
/// </summary>
public sealed record OesisCall(
    int Method,
    string Name,
    string RequestJson,
    string ResponseJson,
    int ReturnCode,
    TimeSpan Elapsed,
    string SourceFile,
    string SourceMember)
{
    /// <summary>The SDK returns 0 or a positive number on success and a negative error code on failure.</summary>
    public bool Succeeded => ReturnCode >= 0;

    /// <summary>The parsed reply, or null if the SDK returned nothing parseable.</summary>
    public JsonNode? Response { get; } = TryParse(ResponseJson);

    /// <summary>The "result" object of a successful reply.</summary>
    public JsonNode? Result => Response?["result"];

    /// <summary>The "error" object of a failed reply.</summary>
    public JsonNode? Error => Response?["error"];

    public DateTime Time { get; } = DateTime.Now;

    private static JsonNode? TryParse(string json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>Raised when the SDK cannot be found, loaded or initialised.</summary>
public sealed class OesisException(string message) : Exception(message);
