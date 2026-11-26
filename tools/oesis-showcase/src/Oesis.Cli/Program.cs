// oesis - a command-line front end to Oesis.Core.
//
//   oesis invoke 0                         call a method with no parameters
//   oesis invoke 100 signature=41          call a method with parameters
//   oesis raw '{"input":{"method":1}}'     send a request exactly as written (several requests run in order)
//   oesis report                           scan this device and print a summary as JSON
//   oesis update                           download the latest SDK and analog.zip
//   oesis methods                          list every SDK method by category
//   oesis install 41                       show the update the SDK has for a product
//   oesis install 41 --yes                 download it, verify its SHA-256 and install it (run as administrator)
//
// The reply JSON goes to stdout; the exit code is 0 on success, 1 on an SDK error.

using System.Text.Json.Nodes;
using Oesis.Core;

// On macOS and Linux the process is ended directly once the work is done: the SDK engine
// crashes during a normal exit there (see Oesis.Core/ProcessExit.cs).
int exitCode = await Run(args);
ProcessExit.Now(exitCode);
return exitCode;

static async Task<int> Run(string[] args)
{
    if (args is ["update"])
    {
        // The SDK is not loaded here, so its files are free to be replaced.
        try
        {
            string script = SdkUpdater.FindDownloader(SdkLocation.Find())
                ?? throw new OesisException("The SDK downloader (sdk-downloader/script) was not found next to the SDK.");
            bool updated = await SdkUpdater.RunAsync(script, Console.WriteLine);
            Console.WriteLine(updated ? "The SDK and its data are up to date." : "The update did not finish.");
            return updated ? 0 : 1;
        }
        catch (OesisException problem)
        {
            Console.Error.WriteLine(problem.Message);
            return 1;
        }
    }

    if (args is ["methods"])
    {
        // Read from the SDK documentation; no SDK call is made.
        Methods.LoadFrom(SdkLocation.Find());
        foreach (SdkMethod method in Methods.All.OrderBy(m => Methods.Categories.ToList().IndexOf(m.Category)).ThenBy(m => m.Id))
        {
            Console.WriteLine($"{method.Category,-11} {method.Id,7}  {method.Name,-44} {(method.NeedsSignature ? "signature" : ""),-10} {(method.ChangesDevice ? "changes the device" : "")}");
        }
        return 0;
    }

    bool report = args is ["report"];
    if (!report && (args.Length < 2 || args[0] is not ("invoke" or "raw" or "install")))
    {
        Console.Error.WriteLine("usage: oesis report");
        Console.Error.WriteLine("       oesis update");
        Console.Error.WriteLine("       oesis methods");
        Console.Error.WriteLine("       oesis invoke <method> [name=value ...]");
        Console.Error.WriteLine("       oesis raw <request-json>");
        Console.Error.WriteLine("       oesis install <signature> [--yes]");
        return 2;
    }

    try
    {
        using var client = new OesisClient(SdkLocation.Find());

        OesisCall setup = client.Setup();
        if (!setup.Succeeded)
        {
            Console.Error.WriteLine(Licensing.DescribeSetupFailure(setup, client.Sdk));
            Console.Error.WriteLine(setup.ResponseJson);
            return 1;
        }

        if (report)
        {
            Console.WriteLine(Report(client));
            return 0;
        }

        if (args[0] == "install")
        {
            return await InstallAsync(client, int.Parse(args[1]), confirmed: args.Contains("--yes"));
        }

        OesisCall call;
        if (args[0] == "raw")
        {
            // Earlier requests set things up for the last one, e.g. load a database, then query it.
            foreach (string request in args[1..^1])
            {
                OesisCall step = client.InvokeRaw(request);
                Console.Error.WriteLine($"{step.Name}: return code {step.ReturnCode}");
            }
            call = client.InvokeRaw(args[^1]);
        }
        else
        {
            var parameters = new JsonObject();
            foreach (string pair in args.Skip(2))
            {
                string[] parts = pair.Split('=', 2);
                if (parts.Length != 2) { Console.Error.WriteLine($"expected name=value, got '{pair}'"); return 2; }
                parameters[parts[0]] = ParseValue(parts[1]);
            }
            call = client.Invoke(int.Parse(args[1]), "CLI", parameters);
        }

        Console.WriteLine(call.ResponseJson);
        Console.Error.WriteLine($"return code {call.ReturnCode}, {call.Elapsed.TotalMilliseconds:F0} ms");
        return call.Succeeded ? 0 : 1;
    }
    catch (Exception problem) when (problem is OesisException or HttpRequestException or IOException)
    {
        Console.Error.WriteLine(problem.Message);
        return 1;
    }
}

// Patch one product: the same three steps as the "Install update" button in the desktop app.
static async Task<int> InstallAsync(OesisClient oesis, int signature, bool confirmed)
{
    oesis.LoadPatchDatabase();
    string before = oesis.GetVersion(signature);
    LatestInstaller? installer = oesis.GetLatestInstaller(signature);
    if (installer is null)
    {
        Console.Error.WriteLine($"The SDK has no installer for signature {signature}.");
        return 1;
    }

    Console.WriteLine($"Product:   {installer.Title}");
    Console.WriteLine($"Installed: {before}");
    Console.WriteLine($"Latest:    {installer.Version}");
    Console.WriteLine($"Installer: {installer.Url}");
    Console.WriteLine($"SHA-256:   {installer.FirstSha256}");
    if (!confirmed)
    {
        Console.WriteLine("Nothing was changed. Add --yes to download and install.");
        return 0;
    }

    Console.WriteLine("Downloading...");
    string file = await Patching.DownloadAsync(installer, Path.Combine(Path.GetTempPath(), "oesis-showcase"));
    Console.WriteLine($"SHA-256 verified: {file}");

    Console.WriteLine("Installing...");
    InstallResult result = oesis.Install(installer, file);
    Console.WriteLine(result.Message);
    Console.WriteLine($"Installed version is now: {oesis.GetVersion(signature)}");
    return result.Succeeded ? 0 : 1;
}

// The same calls the desktop app makes, as one JSON document.
static string Report(OesisClient oesis)
{
    oesis.LoadVulnerabilityDatabase();
    oesis.LoadPatchDatabase();

    var products = new JsonArray();
    foreach (Product product in oesis.Detect())
    {
        LatestInstaller? latest = oesis.GetLatestInstaller(product.Signature);
        products.Add(new JsonObject
        {
            ["signature"] = product.Signature,
            ["name"] = product.Name,
            ["vendor"] = product.Vendor,
            ["categories"] = product.CategoryNames,
            ["version"] = oesis.GetVersion(product.Signature),
            ["cves"] = new JsonArray(oesis.GetVulnerabilities(product.Signature).Cves.Select(c => (JsonNode)c.Id).ToArray()),
            ["latest_version"] = latest?.Version,
            ["installer_url"] = latest?.Url,
        });
    }

    OperatingSystemInfo? os = oesis.GetOperatingSystem();
    DeviceModel model = oesis.GetModel();
    SecurityScore score = oesis.GetSecurityScore();

    return new JsonObject
    {
        ["device"] = new JsonObject
        {
            ["os"] = os?.Name,
            ["version"] = os?.Version,
            ["build"] = os?.Build,
            ["manufacturer"] = model.Manufacturer,
            ["model"] = model.Model,
            ["virtual"] = model.IsVirtual,
        },
        ["security_score"] = !score.IsAvailable ? new JsonObject { ["problem"] = score.Problem } : new JsonObject
        {
            ["total"] = score.Total,
            ["maximum"] = score.Maximum,
            ["status"] = score.Status,
            ["categories"] = new JsonArray(score.Categories.Select(c => (JsonNode)new JsonObject
            {
                ["name"] = c.Name, ["score"] = c.Score, ["max_score"] = c.MaxScore, ["status"] = c.Status,
            }).ToArray()),
        },
        ["products"] = products,
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}

// "41" -> number, "true" -> boolean, anything else -> string.
static JsonNode ParseValue(string text) =>
    long.TryParse(text, out long number) ? JsonValue.Create(number) :
    bool.TryParse(text, out bool flag) ? JsonValue.Create(flag) :
    JsonValue.Create(text);
