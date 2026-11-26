using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>The outcome of removing a product.</summary>
public sealed record RemovalResult(bool Succeeded, string Message);

/// <summary>
/// OESIS AppRemover (the Removal module): uninstall a product silently, without the user
/// clicking through the vendor's uninstaller. Which products and versions it can remove is
/// in the support chart, shown on the Patch Catalog page.
///
///   Method 40000 - Uninstall          run the uninstall
///   Method 40001 - TerminateProduct   stop the product's processes first, if needed
///   Method 40002 - Eliminate          remove what an uninstall left behind
///   Method 40003 - Restore            put back what Eliminate removed
///
/// Needs administrator rights (root on macOS and Linux).
/// </summary>
public static class Removal
{
    /// <summary>
    /// Method 40000 - Uninstall. "auto" lets the SDK drive the uninstall; "native" runs the
    /// vendor's own uninstaller and may show its windows.
    /// </summary>
    public static RemovalResult Uninstall(this OesisClient oesis, int signature, string type = "auto")
    {
        OesisCall call = oesis.Invoke(40000, "Uninstall", new JsonObject
        {
            ["signature"] = signature,
            ["type"] = type,
        });

        if (call.Succeeded) return new RemovalResult(true, "Removed.");

        string reason = call.Error?["description"]?.ToString() is { Length: > 0 } text ? text : "The SDK returned an error";
        return new RemovalResult(false, $"{reason} (code {call.ReturnCode}).");
    }
}
