using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>When the licence runs out, and which SDK modules it has already run out for.</summary>
public sealed record LicenseStatus(DateTime? Expires, IReadOnlyList<string> ExpiredModules, IReadOnlyList<string> Modules)
{
    public bool HasExpiredModules => ExpiredModules.Count > 0;

    /// <summary>One line for the user, e.g. "Licence valid until 2027-02-01 (67 days left)".</summary>
    public string Summary
    {
        get
        {
            if (Expires is not { } date) return "The SDK did not report a licence expiry date.";
            int days = (int)(date - DateTime.Now).TotalDays;
            return days < 0
                ? $"The licence expired on {date:yyyy-MM-dd}."
                : $"Licence valid until {date:yyyy-MM-dd} ({days} days left).";
        }
    }
}

/// <summary>
/// Licence problems, explained. The SDK needs two files from the same evaluation package:
/// license.cfg and pass_key.txt. Contact oem@opswat.com for an evaluation licence or a renewal.
/// </summary>
public static class Licensing
{
    /// <summary>
    /// Method 2 - GetLicenseInfo. Each licensed module (detection, manageability, vulnerability,
    /// ...) has its own expiry time, as Unix seconds, and an "expired" flag.
    /// </summary>
    public static LicenseStatus GetLicenseStatus(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(2, "GetLicenseInfo");
        if (call.Result is not JsonObject modules) return new LicenseStatus(null, [], []);

        var names = new List<string>();
        var expired = new List<string>();
        DateTime? earliest = null;

        foreach (var (name, module) in modules)
        {
            if (module is not JsonObject details || details["expiration"] is null) continue; // "method", "code", ...
            names.Add(name);
            if (details["expired"]?.ToString() == "true") expired.Add(name);

            if (long.TryParse(details["expiration"]!.ToString(), out long seconds) && seconds > 0)
            {
                DateTime date = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
                if (earliest is null || date < earliest) earliest = date;
            }
        }
        return new LicenseStatus(earliest, expired, names);
    }

    /// <summary>
    /// Why wa_api_setup failed, in words. The return codes are from the SDK reference
    /// (https://software.opswat.com/OESIS_V4/html/c_return_codes.html).
    /// </summary>
    public static string DescribeSetupFailure(OesisCall setup, SdkLocation sdk) => setup.ReturnCode switch
    {
        -2 => $"The SDK did not accept the licence (WAAPI_ERROR_LICENSE_MISSING, code -2). " +
              $"{sdk.LicenseFile} is damaged or is not an OESIS licence. Copy license.cfg again from your evaluation package.",
        -3 => $"The pass key does not match the licence (WAAPI_ERROR_LICENSE_MISMATCH, code -3). " +
              $"Use the license.cfg and pass_key.txt from the same evaluation package, in {sdk.LicenseDirectory}.",
        -8 => "The licence has expired (WAAPI_ERROR_COMPONENT_LICENSE_EXPIRED, code -8). Contact oem@opswat.com for a renewal.",
        int code => $"The SDK could not be started: wa_api_setup returned code {code}. " +
                    "Check the licence files, and that the SDK files in " + sdk.SdkDirectory + " are complete.",
    };
}
