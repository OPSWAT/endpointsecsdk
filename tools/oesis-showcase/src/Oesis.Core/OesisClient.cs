using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>
/// The OESIS SDK in three steps:
///
///   1. Setup()    - load libwaapi and hand it the licence        (wa_api_setup)
///   2. Invoke()   - send {"input": {"method": N, ...}}, get JSON  (wa_api_invoke)
///   3. Dispose()  - shut the SDK down                             (wa_api_teardown)
///
/// The capability classes next to this file (Products, Compliance, Vulnerabilities,
/// Patching, DeviceInfo) are thin, named wrappers around Invoke().
/// Method reference: https://software.opswat.com/OESIS_V4/html/c_method.html
/// </summary>
public sealed class OesisClient : IDisposable
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private readonly object _gate = new();

    public OesisClient(SdkLocation sdk) => Sdk = sdk;

    // ---- The last scan, kept on disk ---------------------------------------------------
    //
    // Every reply of a scan can be saved, and a client can be created that answers from that
    // file instead of calling the SDK. The app uses this to open instantly with the previous
    // results: it runs its normal scan code against the saved replies, then scans for real.

    private readonly List<OesisCall> _session = [];
    private Dictionary<string, OesisCall>? _saved;

    /// <summary>Where the last scan is kept.</summary>
    public static string CacheFile => Path.Combine(OesisLog.DataFolder, "last-scan.json");

    /// <summary>True when this client answers from a saved scan and never calls the SDK.</summary>
    public bool IsFromCache => _saved is not null;

    /// <summary>A client that answers from the saved scan, or null when there is none.</summary>
    public static OesisClient? FromCache(SdkLocation sdk)
    {
        if (!File.Exists(CacheFile)) return null;
        try
        {
            var saved = new Dictionary<string, OesisCall>();
            foreach (JsonNode? call in JsonNode.Parse(File.ReadAllText(CacheFile))!.AsArray())
            {
                string request = call!["request"]!.ToString();
                saved[request] = new OesisCall(
                    call["method"]!.GetValue<int>(), call["name"]!.ToString(), request, call["response"]!.ToString(),
                    call["return_code"]!.GetValue<int>(), TimeSpan.Zero, "", "");
            }
            return new OesisClient(sdk) { _saved = saved, IsReady = true };
        }
        catch (Exception problem) when (problem is IOException or JsonException or InvalidOperationException or NullReferenceException)
        {
            return null; // an unreadable cache is the same as no cache
        }
    }

    /// <summary>Saves every reply this client has received, for FromCache to read next time.</summary>
    public void SaveCache()
    {
        JsonArray calls;
        lock (_session)
        {
            calls = new JsonArray(_session.Where(c => c.Method >= 0).Select(c => (JsonNode)new JsonObject
            {
                ["method"] = c.Method,
                ["name"] = c.Name,
                ["request"] = c.RequestJson,
                ["response"] = c.ResponseJson,
                ["return_code"] = c.ReturnCode,
            }).ToArray());
        }
        Directory.CreateDirectory(OesisLog.DataFolder);
        File.WriteAllText(CacheFile, calls.ToJsonString());
    }

    /// <summary>Forgets the replies recorded so far, before a new scan is recorded.</summary>
    public void ClearSession()
    {
        lock (_session) _session.Clear();
    }

    public SdkLocation Sdk { get; }

    public bool IsReady { get; private set; }

    /// <summary>Raised after every SDK call, on the thread that made the call.</summary>
    public event Action<OesisCall>? CallCompleted;

    /// <summary>Loads the SDK and initialises it with the licence. Call once, before Invoke.</summary>
    public OesisCall Setup()
    {
        if (IsFromCache)
            return new OesisCall(-1, "wa_api_setup", "", "", 0, TimeSpan.Zero, nameof(OesisClient) + ".cs", nameof(Setup));

        OesisLog.TrimSdkDebugLog();
        OesisNative.Load(Sdk.LibraryPath);

        // license.cfg is JSON: { "license": "...", "license_key": "..." }
        string notALicence = $"{Sdk.LicenseFile} is not a valid OESIS licence file. " +
                             "Copy license.cfg again from your evaluation package, or contact oem@opswat.com.";
        JsonNode? license;
        try { license = JsonNode.Parse(File.ReadAllText(Sdk.LicenseFile)); }
        catch (JsonException) { throw new OesisException(notALicence); }

        if (license is not JsonObject || license["license"] is null || license["license_key"] is null)
            throw new OesisException(notALicence);

        string passKey = File.ReadAllText(Sdk.PassKeyFile).Trim();
        if (passKey == "")
            throw new OesisException($"{Sdk.PassKeyFile} is empty. Copy pass_key.txt again from your evaluation package.");

        string request = SetupRequest(
            passKey: passKey,
            license: license["license"]!.ToString(),
            licenseKey: license["license_key"]!.ToString());

        var timer = Stopwatch.StartNew();
        int returnCode;
        string response;
        lock (_gate) returnCode = OesisNative.Setup(request, out response);

        // The request that is recorded and shown never contains the licence itself.
        const string hidden = "<from your licence files>";
        string shown = SetupRequest(hidden, hidden, hidden);

        IsReady = returnCode >= 0;
        return Record(new OesisCall(-1, "wa_api_setup", shown, response, returnCode, timer.Elapsed,
            nameof(OesisClient) + ".cs", nameof(Setup)));
    }

    /// <summary>
    /// Calls one SDK method. <paramref name="parameters"/> are the method's inputs,
    /// for example { "signature": 41 }.
    /// </summary>
    public OesisCall Invoke(
        int method,
        string name,
        JsonObject? parameters = null,
        [CallerFilePath] string sourceFile = "",
        [CallerMemberName] string sourceMember = "")
    {
        var input = new JsonObject { ["method"] = method };
        if (parameters is not null)
        {
            foreach (var (key, value) in parameters) input[key] = value?.DeepClone();
        }
        string request = new JsonObject { ["input"] = input }.ToJsonString(Pretty);
        string source = Path.GetFileName(sourceFile.Replace('\\', '/'));

        if (_saved is not null)
        {
            // Answer from the saved scan. A request that was not saved fails like an SDK error would.
            return _saved.TryGetValue(request, out OesisCall? saved)
                ? Record(saved with { Name = name, SourceFile = source, SourceMember = sourceMember })
                : new OesisCall(method, name, request, "", -1, TimeSpan.Zero, source, sourceMember);
        }

        var timer = Stopwatch.StartNew();
        int returnCode;
        string response;
        lock (_gate) returnCode = OesisNative.Invoke(request, out response); // one call at a time

        return Record(new OesisCall(method, name, request, response, returnCode, timer.Elapsed, source, sourceMember));
    }

    /// <summary>Sends a request exactly as written. Used by the "try any method" console.</summary>
    public OesisCall InvokeRaw(string requestJson)
    {
        int method = -1;
        try { method = JsonNode.Parse(requestJson)?["input"]?["method"]?.GetValue<int>() ?? -1; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }

        var timer = Stopwatch.StartNew();
        int returnCode;
        string response;
        lock (_gate) returnCode = OesisNative.Invoke(requestJson, out response);

        string name = Methods.All.FirstOrDefault(m => m.Id == method)?.Name ?? "Custom request";
        return Record(new OesisCall(method, name, requestJson, response, returnCode, timer.Elapsed,
            nameof(OesisClient) + ".cs", nameof(InvokeRaw)));
    }

    public void Dispose()
    {
        if (IsFromCache) return; // nothing was loaded

        // macOS and Linux: tearing the SDK down crashes the process (see ProcessExit). The
        // process is ended with ProcessExit.Now instead, which needs no teardown.
        if (ProcessExit.Contained) return;

        lock (_gate)
        {
            OesisNative.Teardown();
            IsReady = false;
        }
    }

    private static string SetupRequest(string passKey, string license, string licenseKey) =>
        new JsonObject
        {
            // The SDK's own debug log (v4Debug), when it has been turned on. Leaving "config_debug" out turns it off.
            ["config_debug"] = !OesisLog.SdkDebugEnabled ? null : new JsonObject
            {
                ["debug_log_level"] = "ALL",
                ["debug_log_output_path"] = OesisLog.SdkDebugFolder.Replace('\\', '/'),
            },
            ["config"] = new JsonObject
            {
                ["passkey_string"] = passKey,
                ["license_bytes"] = license,
                ["license_key_bytes"] = licenseKey,
                ["enable_pretty_print"] = true,
                ["silent_mode"] = true,
                ["online_mode"] = false,
            },
        }.ToJsonString(Pretty);

    private OesisCall Record(OesisCall call)
    {
        if (!IsFromCache)
        {
            lock (_session) _session.Add(call);
            OesisLog.Write(call);
        }
        CallCompleted?.Invoke(call);
        return call;
    }
}
