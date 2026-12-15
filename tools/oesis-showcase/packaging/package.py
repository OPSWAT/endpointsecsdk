#!/usr/bin/env python3
"""Build the OESIS Explorer evaluator packages: one self-contained ZIP per platform.

    python packaging/package.py                 # win-x64 and linux-x64
    python packaging/package.py win-x64         # one platform
    python packaging/package.py --skip-publish  # re-zip what dist/publish already holds
    python packaging/package.py --native        # native build for the platform this runs on

Needs the .NET 9 SDK. Writes to tools/oesis-showcase/dist (git-ignored):

    OESIS-Explorer-<version>-<platform>.zip
    OESIS-Explorer-<version>-<platform>-native.zip   (with --native)
    SHA256SUMS.txt

The ordinary build is one file with the .NET runtime inside it. The native build (--native)
is compiled ahead of time to machine code: no .NET runtime inside, about half the download,
and the app's graphics libraries sit beside it as separate files. A native build can only be
made on the platform it is for, and needs that platform's C++ build tools (on Windows:
Visual Studio with "Desktop development with C++"; on Linux: clang and zlib1g-dev).

Each ZIP holds the app, START-HERE.txt and this repository's SDK downloader, laid out so
the app finds what the downloader fetches. It never holds the OESIS SDK, the catalog or
licence material: only the files listed in this script go in, and the finished ZIP is
checked for anything that must not be there before its checksum is written.

The version is <Version> in Directory.Build.props.

To have every build also copied somewhere (a shared or synced folder, say), put that folder's
path on the first line of packaging/copy-to.local.txt. The file is git-ignored, so the path
stays on this machine. The ZIPs and SHA256SUMS.txt are copied there after each run.
"""
import hashlib
import os
import re
import shutil
import subprocess
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.dirname(HERE)                       # tools/oesis-showcase
REPO = os.path.dirname(os.path.dirname(PROJECT))      # repository root
DIST = os.path.join(PROJECT, "dist")

PLATFORMS = {
    "win-x64": {
        "name": "Windows x64",
        "app": "OesisShowcase.exe",
        "sep": "\\",
        "library": "libwaapi.dll",
        "admin": "Administrator",
        "get_started": os.path.join(REPO, "get-started.bat"),
        "download_steps": (
            "Double-click get-started.bat (next to this file).\n\n"
            "It checks the three files from step 1, then runs OPSWAT's SDK downloader. The\n"
            "downloader is a Python script: if Python 3 is not installed, get-started.bat\n"
            "offers to install it with winget. If it says Python is still not found, close\n"
            "the window and run get-started.bat once more.\n\n"
            "When it prints \"Setup complete\", go to step 3. (Its last line mentions the\n"
            "repository's samples; you can ignore that.)"),
        "launch_steps": (
            "Double-click OesisShowcase.exe.\n\n"
            "Windows may show \"Windows protected your PC\" the first time, because the app\n"
            "is not code-signed: choose \"More info\", then \"Run anyway\"."),
        "self_test": "\"OesisShowcase.exe --self-test results\" checks every page and writes a report to the \"results\" folder.",
    },
    "linux-x64": {
        "name": "Linux x64",
        "app": "OesisShowcase",
        "sep": "/",
        "library": "libwaapi.so",
        "admin": "root",
        "get_started": os.path.join(HERE, "get-started.sh"),
        "download_steps": (
            "In a terminal, in this folder, run:\n\n"
            "    sh get-started.sh\n\n"
            "It checks the three files from step 1, then runs OPSWAT's SDK downloader. The\n"
            "downloader is a Python script and needs Python 3 with the \"requests\" package\n"
            "(Ubuntu/Debian: sudo apt install python3 python3-requests).\n\n"
            "When it prints \"Setup complete\", go to step 3."),
        "launch_steps": (
            "In a terminal, in this folder, run:\n\n"
            "    chmod +x OesisShowcase\n"
            "    ./OesisShowcase\n\n"
            "It needs a desktop session (X11 or Wayland)."),
        "self_test": "\"./OesisShowcase --self-test results\" checks every page and writes a report to the \"results\" folder.",
    },
}

# Nothing matching these may be in a package. Checked against the finished ZIP.
FORBIDDEN = [
    r"(^|/)license\.cfg$", r"(^|/)pass_?key\.txt$", r"(^|/)download_token\.txt$",
    r"(^|/)download_status\.json$", r"\.log$", r"(^|/)OPSWAT-SDK(/|$)", r"(^|/)extract(/|$)",
    r"(^|/)libwa[^/]*\.(dll|so|dylib)$", r"\.dat$", r"(^|/)__pycache__(/|$)", r"\.pyc$",
]

LICENCE_FOLDER_NOTE = """Put the three files from your OPSWAT evaluation package in this folder:

    license.cfg
    pass_key.txt
    download_token.txt

See START-HERE.txt in the folder above. Contact oem@opswat.com for an evaluation package.
"""


def version():
    props = open(os.path.join(PROJECT, "Directory.Build.props"), encoding="utf-8").read()
    found = re.search(r"<Version>([^<]+)</Version>", props)
    if not found:
        sys.exit("Directory.Build.props has no <Version>.")
    return found.group(1).strip()


def host_platform():
    return "win-x64" if sys.platform.startswith("win") else "linux-x64"


def publish(platform, native):
    out = os.path.join(DIST, "publish", platform + ("-native" if native else ""))
    if os.path.isdir(out):
        shutil.rmtree(out)
    command = ["dotnet", "publish", os.path.join(PROJECT, "src", "Oesis.Showcase"), "-c", "Release", "-r", platform,
               "-p:DebugType=none", "-o", out, "-nologo", "-v", "quiet"]
    environment = dict(os.environ)
    if native:
        # Ahead-of-time compilation. See the PublishAot settings in Oesis.Showcase.csproj.
        command += ["-p:PublishAot=true"]
        # The linker step finds Visual Studio with vswhere.exe, which is not on the PATH by default.
        installer = os.path.join(os.environ.get("ProgramFiles(x86)", ""), "Microsoft Visual Studio", "Installer")
        if os.path.isdir(installer):
            environment["PATH"] = environment.get("PATH", "") + os.pathsep + installer
    else:
        command += ["--self-contained", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
                    # Compressing the bundled files halves the size of the app on disk. No code changes.
                    "-p:EnableCompressionInSingleFile=true"]
    subprocess.run(command, check=True, env=environment)
    return out


def start_here(platform, ver, native):
    facts = PLATFORMS[platform]
    text = open(os.path.join(HERE, "START-HERE.txt"), encoding="utf-8").read()
    values = dict(facts, version=ver, platform=facts["name"])
    if native:
        kind = ".dll" if platform.startswith("win") else ".so"
        values["launch_steps"] += (
            "\n\nKeep the %s files that came in this folder next to %s: they draw the\n"
            "window, and the app does not start without them." % (kind, facts["app"]))
    for key in ("version", "platform", "sep", "library", "admin", "download_steps", "launch_steps", "self_test"):
        text = text.replace("{" + key + "}", values[key])
    return text


def package(platform, ver, skip_publish, native=False):
    facts = PLATFORMS[platform]
    suffix = "-native" if native else ""
    published = os.path.join(DIST, "publish", platform + suffix) if skip_publish else publish(platform, native)
    windows = platform.startswith("win")
    newline = "\r\n" if windows else "\n"

    def text(content):
        return content.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")

    def source(path):
        return open(path, "rb").read()

    def script(path):  # a text file whose line endings must suit the platform that runs it
        return text(open(path, encoding="utf-8").read())

    # Everything that goes in, by name. Nothing is copied by folder or wildcard except the
    # downloader's own .py files.
    files = {
        facts["app"]: source(os.path.join(published, facts["app"])),
        "sample-policy.json": source(os.path.join(published, "sample-policy.json")),
        "START-HERE.txt": text(start_here(platform, ver, native)),
        "sdkroot": b"",  # marks the folder the downloader and the app treat as the root
        "eval-license/PUT-LICENCE-FILES-HERE.txt": text(LICENCE_FOLDER_NOTE),
        os.path.basename(facts["get_started"]): script(facts["get_started"]),
    }
    if native:
        # The graphics libraries Avalonia loads. In the ordinary build they are inside the app file.
        for name in sorted(os.listdir(published)):
            if name.lower().endswith((".dll", ".so")):
                files[name] = source(os.path.join(published, name))
    downloader = os.path.join(REPO, "sdk-downloader", "script", "src")
    for name in sorted(os.listdir(downloader)):
        if name.endswith(".py"):
            files["sdk-downloader/script/src/" + name] = source(os.path.join(downloader, name))

    folder = "OESIS-Explorer-%s-%s" % (ver, platform)
    target = os.path.join(DIST, folder + suffix + ".zip")
    executable = {facts["app"], "get-started.sh"} if not windows else set()
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name in sorted(files):
            info = zipfile.ZipInfo(folder + "/" + name, date_time=(2026, 1, 1, 0, 0, 0))  # fixed date: same input, same ZIP
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = (0o755 if name in executable else 0o644) << 16
            archive.writestr(info, files[name])

    check(target)
    return target


def check(target):
    """Fails if the finished ZIP holds anything it must not."""
    with zipfile.ZipFile(target) as archive:
        names = archive.namelist()
        bad = [name for name in names if any(re.search(rule, name, re.IGNORECASE) for rule in FORBIDDEN)]
        if bad:
            os.remove(target)
            sys.exit("Refusing to package: %s contained %s" % (os.path.basename(target), ", ".join(bad)))
        if archive.testzip() is not None:
            sys.exit("%s is damaged." % target)


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def copy_out(names):
    """Copies the named files from dist to the folder in copy-to.local.txt, when there is one."""
    note = os.path.join(HERE, "copy-to.local.txt")
    if not os.path.isfile(note):
        return
    lines = [line.strip() for line in open(note, encoding="utf-8") if line.strip() and not line.startswith("#")]
    if not lines:
        return
    folder = os.path.expandvars(os.path.expanduser(lines[0]))
    os.makedirs(folder, exist_ok=True)
    for name in names:
        shutil.copy2(os.path.join(DIST, name), os.path.join(folder, name))
    print("Copied %d files to %s" % (len(names), folder))


def main(arguments):
    skip_publish = "--skip-publish" in arguments
    native = "--native" in arguments
    platforms = [a for a in arguments if not a.startswith("--")] or ([host_platform()] if native else list(PLATFORMS))
    if native and platforms != [host_platform()]:
        sys.exit("A native build can only be made on its own platform. This machine builds %s." % host_platform())
    for platform in platforms:
        if platform not in PLATFORMS:
            sys.exit("Unknown platform %s. Choose from: %s" % (platform, ", ".join(PLATFORMS)))

    ver = version()
    os.makedirs(DIST, exist_ok=True)
    built = [package(platform, ver, skip_publish, native) for platform in platforms]

    # One checksum file for every package of this version in dist, in sha256sum's format.
    every = sorted(name for name in os.listdir(DIST) if re.fullmatch(r"OESIS-Explorer-%s-.+\.zip" % re.escape(ver), name))
    with open(os.path.join(DIST, "SHA256SUMS.txt"), "w", encoding="utf-8", newline="\n") as sums:
        for name in every:
            sums.write("%s  %s\n" % (sha256(os.path.join(DIST, name)), name))

    for path in built:
        print("%s  %.1f MB  sha256 %s" % (os.path.basename(path), os.path.getsize(path) / 1048576.0, sha256(path)))
    print("Checksums: %s" % os.path.join(DIST, "SHA256SUMS.txt"))
    copy_out(every + ["SHA256SUMS.txt"])


if __name__ == "__main__":
    main(sys.argv[1:])
