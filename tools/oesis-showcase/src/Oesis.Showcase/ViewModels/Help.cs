namespace Oesis.Showcase.ViewModels;

/// <summary>One page of the app, as the Help window describes it.</summary>
public sealed record HelpPage(string Section, string Name, string Shows, string Methods);

/// <summary>One way to build what this app shows into a product of your own.</summary>
public sealed record HelpIdea(string Title, string What, string How);

/// <summary>A prompt a developer can paste into Claude to learn more or to start building.</summary>
public sealed record HelpPrompt(string Title, string Text);

/// <summary>
/// Everything the Help window says. It is plain text kept in one file, so it is easy to
/// correct when a page changes: the window (Views/HelpWindow.axaml) only lays it out.
/// </summary>
public sealed class HelpView
{
    public string About { get; } =
        "OESIS Explorer shows what the OPSWAT OESIS Framework SDK can tell you about an endpoint: its security " +
        "posture, installed applications, vulnerabilities, patches, drivers and removable software. Everything on " +
        "screen comes from a real SDK call made on this device, and every number can be followed to the exact " +
        "request and reply that produced it.";

    public string HowToUse { get; } =
        "1.  Press Scan again (bottom left) to scan this device. The last scan is shown when the app opens.\n" +
        "2.  Open a page from the side bar. Each page says at the top which SDK methods it uses.\n" +
        "3.  Select a finding and choose Inspect SDK call to see the JSON request and reply behind it.\n" +
        "4.  Open the Console to run any method yourself, and Copy as code to take the call into your own project.\n" +
        "5.  Press Tour (top right) for a ten-stop walk through the app in the order a demo tells the story.";

    public string HowItWorks { get; } =
        "The SDK is one native library, libwaapi, with four functions: wa_api_setup, wa_api_invoke, wa_api_free and " +
        "wa_api_teardown. Every call is a JSON request with a method number and returns a JSON reply, so it is the " +
        "same from C, C++, C#, Go, Python or Rust. In this app all SDK code is in the small Oesis.Core library " +
        "(src/Oesis.Core), written to be read and copied. The source is in the OPSWAT/endpointsecsdk repository on " +
        "GitHub, under tools/oesis-showcase.";

    public IReadOnlyList<HelpPage> Pages { get; } =
    [
        new("", "Overview", "The device, its security score, what lowered the score, inventory totals and one row per security control. Each deduction opens its evidence.", "GetSecurityScore 111"),
        new("Posture", "Compliance", "PCI DSS endpoint controls with the evidence behind each verdict, built from the security product checks: antimalware, firewall, disk encryption, patch management and more.", "1000, 1001, 1002, 1004, 1007, 1009"),
        new("Posture", "Access policy", "A device posture policy you can edit. Tick what each application, file share or VPN requires and see at once whether this device is allowed or blocked, and why.", "none: uses the scan's findings"),
        new("Posture", "Browsers", "The extensions installed in each browser.", "2000"),
        new("Posture", "Location", "Country, coordinates and a map of where the device is.", "30011"),
        new("Posture", "Device", "Operating system, model and hardware.", "1, 30001, 30003, 30006"),
        new("Endpoint detection", "Endpoint Detection", "Finding CVEs on the endpoint, step by step with live SDK calls. A picture of the workflow (endpoint, your server, your database) animates as it runs, with the files the endpoint needs and their sizes.", "50520, 0, 100, 50505"),
        new("Endpoint detection", "Applications", "Installed products with their categories and CVEs, the raw replies, installing a patch, rollback and CSV export.", "0, 100, 50505, 50300, 50301"),
        new("Endpoint detection", "Vulnerabilities", "Every CVE that applies to an installed version: finding and available update side by side, CVSS, EPSS, the fix, and a link to tri.opswat.com.", "50520, 50505"),
        new("Endpoint detection", "OS Patches", "The operating system assessed through its own updater (Windows Update Agent, APT): patches to install with the CVEs each removes, every installed patch, and the OS CVEs.", "0 (category 12), 1013, 1023, 50302, 50505"),
        new("Endpoint detection", "BIOS and drivers", "BIOS version, installed drivers with the update available for each, and the CVEs open in BIOS, firmware and drivers where the SDK covers the manufacturer.", "50900 to 50904"),
        new("Centralized detection", "Centralized Detection", "The same result worked out on a server. The endpoint sends a small inventory; an emulated partner server matches it against the catalogue files and stores the result in a database.", "endpoint: 0, 100. Server: none, it reads the catalogue files"),
        new("Catalog", "Posture Catalog", "The support chart: every product the SDK recognises, its categories, the methods it answers and which need Administrator.", "none: reads the catalogue files"),
        new("Catalog", "Patch Catalog", "The products the SDK can patch, with the latest version, release date, download URL, SHA-256, architecture, reboot and rollback support.", "none: reads the catalogue files"),
        new("Catalog", "Vulnerability Catalog", "Every CVE in the OESIS catalogue, searchable, with details, affected products and the count of CVE-to-application and CVE-to-patch mappings.", "none: reads the catalogue files"),
        new("Removal", "AppRemover", "The installed applications the SDK can uninstall silently, with an Uninstall action.", "40000"),
        new("Developer", "Console", "Choose a method and an application, run it and read the reply. Lists every method in the SDK documentation; Copy as code gives the call as source.", "any"),
        new("Developer", "Build", "The SDK build and data dates, what the last update check found, and the files to deploy for each module with sizes and how often they change.", "2"),
        new("Developer", "Logs", "The app's log of every SDK call, searchable, and the SDK's own debug log, which can be switched on without restarting.", "none"),
    ];

    public IReadOnlyList<HelpIdea> Ideas { get; } =
    [
        new("Gate access on device posture (ZTNA, VPN, NAC, SSO)",
            "Before a device reaches an application or network, check that antimalware is on and current, the disk is encrypted, the firewall is on and the OS is patched.",
            "See Compliance and Access policy. Call the posture methods at connect time and at an interval, send the JSON to your policy engine, and return allow or block with the reason. Access policy shows one way to turn findings into a decision."),
        new("Add vulnerability detection to an existing agent",
            "Report the CVEs in installed third-party applications and in the operating system, with severity, CVSS and EPSS, without running a network scanner.",
            "See Endpoint Detection, Applications and Vulnerabilities. Load the vulnerability database (50520), detect products (0) and call GetProductVulnerability (50505) for each. The Build page shows the files this adds to your agent, from the compact v2mod-vuln-oft.dat to the full v2mod.dat with wuov2.dat."),
        new("Keep the agent small: match CVEs on your server",
            "The endpoint sends only its inventory (a few kilobytes). Your server matches it against the OESIS catalogue files, so no vulnerability database is shipped to endpoints and one catalogue serves the whole fleet.",
            "See Centralized Detection. The endpoint calls DetectProducts and GetVersion; the server reads vuln_associations.json, cves.json and patch_associations.json. The C# is in Oesis.Core/CentralizedDetection.cs and the Python originals are in tools/python-vapm-scanner. If you already collect a software inventory, you may not need the SDK on the endpoint at all."),
        new("Patch third-party applications",
            "Offer one-click or automatic updates for hundreds of applications, with the download verified before it runs.",
            "See Applications and Patch Catalog. LoadPatchDatabase (50302), GetLatestInstaller (50300) for the URL and SHA-256, then InstallFromFiles (50301). The Patch Catalog shows which products support rollback and which need a reboot."),
        new("Operating-system patch and CVE reporting",
            "Show which OS updates are missing, which are installed and which CVEs each missing update removes, on Windows, macOS and Linux.",
            "See OS Patches. Find the OS updater with DetectProducts (category 12), then GetMissingPatches (1013), GetInstalledPatches (1023) and GetProductVulnerability (50505) with the updater's signature. Code: Oesis.Core/OsScan.cs."),
        new("Remove unwanted or conflicting software",
            "Uninstall a competing security product before installing yours, or remove prohibited applications, silently.",
            "See AppRemover. The uninstall is method 40000; the Posture Catalog lists which products support it."),
        new("Compliance evidence for audits",
            "Produce per-device evidence for PCI DSS, HIPAA or your own baseline, keeping \"no data\" apart from \"fail\".",
            "See Compliance. Each control keeps the SDK reply it was decided from, so the evidence can be stored with the verdict."),
        new("Plan the deployment",
            "Know what ships with your product and what must be refreshed: engine libraries change about every two weeks, data files about every four hours.",
            "See Build. Tick the modules you need and choose Copy sizing sheet. Oesis.Core/SdkUpdater.cs shows how to check for new data with one small HTTP request before downloading anything."),
    ];

    private const string Context =
        "I am integrating the OPSWAT OESIS Framework SDK (V4). It is a native library, libwaapi, with four functions: " +
        "wa_api_setup, wa_api_invoke, wa_api_free and wa_api_teardown. Every call takes a JSON request with a method " +
        "number and returns JSON. Reference code is in the public GitHub repository OPSWAT/endpointsecsdk, including a " +
        "C# sample app under tools/oesis-showcase whose SDK code is in src/Oesis.Core. ";

    public IReadOnlyList<HelpPrompt> Prompts { get; } =
    [
        new("Understand the SDK from this app's code",
            Context + "Read tools/oesis-showcase/src/Oesis.Core in that repository and explain, file by file, how the app sets up the SDK, makes a call, reads the reply and shuts down. Then list the ten methods I should learn first and what each returns."),
        new("Port the wrapper to my language",
            Context + "Write the equivalent of Oesis.Core/OesisClient.cs in [Go / Python / Rust / C++]: load libwaapi, call wa_api_setup with the licence configuration, wrap wa_api_invoke so it takes and returns JSON, free the reply with wa_api_free, and tear down cleanly. Include error handling for negative return codes."),
        new("Add a posture check to my access flow",
            Context + "My product is a [VPN / ZTNA / SSO] client written in [language]. Design a posture check that runs at connect time: is antimalware running with current definitions, is the disk encrypted, is the firewall on, is the OS patched. Show the SDK calls, the JSON I should send to my server, and how to turn it into an allow or block decision with a reason the user can read."),
        new("Endpoint detection or centralized detection?",
            Context + "Compare finding CVEs on the endpoint (GetProductVulnerability with the vulnerability database on each device) with matching on my server (the endpoint sends an inventory and the server reads vuln_associations.json, cves.json and patch_associations.json). I have [number] endpoints, and they are [always online / often offline]. Recommend one, and list the files, sizes and update schedule for each side."),
        new("Build the server side of centralized detection",
            Context + "Using Oesis.Core/CentralizedDetection.cs and tools/python-vapm-scanner as the reference, write a service in [language] that receives an endpoint's inventory (signature id, product id, version), matches it against the analog catalogue files, and stores one row per product and CVE in [PostgreSQL / my database]. Explain how the version ranges are compared and how to reload the catalogue when it changes."),
        new("Patch an application safely",
            Context + "Write the code to update one application: load the patch database (50302), call GetLatestInstaller (50300), download the installer, check its SHA-256 against the value the SDK returned, and install it with InstallFromFiles (50301). Cover products that need a reboot, products that must be closed first, and what to report to the user at each step."),
        new("Report operating-system patches and CVEs",
            Context + "Using Oesis.Core/OsScan.cs as the reference, explain how to find the operating system's updater with DetectProducts (category 12), list missing and installed patches (1013, 1023) and get the OS CVEs (50505). Point out what differs between Windows, macOS and Linux, including the request options and how a CVE is tied to the update that fixes it."),
        new("Explain a reply I do not understand",
            Context + "Here is a request I sent and the reply I received. Explain every field, tell me what the return code means, and say what I should check next.\n\n[paste the request and reply: Inspect SDK call or the Console page has a copy button]"),
        new("Plan deployment and updates",
            Context + "I need the [Posture / Vulnerability / Patch / AppRemover] modules on [Windows / macOS / Linux]. List the libraries and data files to ship, which are engine files (released about every two weeks) and which are data files (released about every four hours), and design an update job that checks whether the data has changed before downloading it."),
    ];
}
