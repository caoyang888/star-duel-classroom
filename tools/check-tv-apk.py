#!/usr/bin/env python3
"""Check the installed-TV entry and native input bridge in an assembled pilot APK."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET

A = "{http://schemas.android.com/apk/res/android}"
TV = "net.novaclassroom.tv.NovaTvActivity"
BRIDGE = "net.novaclassroom.tv.RemoteKeyPolicy"
MAIN = "android.intent.action.MAIN"
LEANBACK = "android.intent.category.LEANBACK_LAUNCHER"


def android_name(element):
    return element.get(A + "name")


def main_tv_filter(node):
    return any(MAIN in {android_name(x) for x in intent.findall("action")}
               and LEANBACK in {android_name(x) for x in intent.findall("category")}
               and intent.find("data") is None for intent in node.findall("intent-filter"))


def inspect_manifest(xml):
    manifest = ET.fromstring(xml)
    app = manifest.find("application")
    package = manifest.get("package")
    if manifest.tag != "manifest" or not package or app is None or manifest.get("split"):
        raise ValueError("Expected a complete base APK manifest, not a configuration split.")
    launchers = [node for node in app if node.tag in ("activity", "activity-alias") and main_tv_filter(node)]
    if len(launchers) != 1 or launchers[0].tag != "activity" or android_name(launchers[0]) != TV:
        raise ValueError("The sole TV launcher must be NovaTvActivity with MAIN and LEANBACK_LAUNCHER in the same filter.")
    entry = launchers[0]
    if entry.get(A + "exported") != "true" or any(node.get(A + "enabled") == "false" for node in (entry, app)):
        raise ValueError("The TV application and its exported launcher must be enabled.")
    if entry.get(A + "screenOrientation") not in ("landscape", "0", "0x0", "0x00000000"):
        raise ValueError("The merged TV launcher must be landscape.")
    banner = entry.get(A + "banner", app.get(A + "banner", ""))
    if not banner.startswith("@") or banner in ("@null", "@0", "@0x0", "@0x00000000"):
        raise ValueError("The merged TV launcher must reference a banner resource.")
    for feature in ("android.hardware.touchscreen", "android.software.leanback"):
        matches = [item for item in manifest.findall("uses-feature") if android_name(item) == feature]
        if len(matches) != 1 or matches[0].get(A + "required") != "false":
            raise ValueError(f"{feature} must be explicitly optional for this pilot.")
    if "android.permission.INTERNET" not in {android_name(x) for x in manifest.findall("uses-permission")}:
        raise ValueError("No Internet permission survived the merge.")
    if app.get(A + "debuggable") != "true" or app.get(A + "usesCleartextTraffic") != "true":
        raise ValueError("This checker is only for the debug classroom HTTP/WS pilot.")
    return package


def inspect_dex(output):
    defined = set()
    for line in output.splitlines():
        parts = line.split(None, 5)
        if len(parts) == 6 and parts[0] == "C" and parts[1] in ("d", "k"):
            defined.add(parts[-1])
    missing = {TV, BRIDGE} - defined
    if missing:
        raise ValueError(f"Missing Android TV classes in APK DEX: {', '.join(sorted(missing))}")


def check(archive, analyzer, run=subprocess.check_output):
    if archive.suffix.lower() != ".apk" or not archive.is_file():
        raise ValueError("Supply an assembled .apk file, not a Gradle export directory.")
    with archive.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    package = inspect_manifest(run([str(analyzer), "manifest", "print", str(archive)], timeout=90))
    dex = run([str(analyzer), "dex", "packages", "--defined-only", str(archive)],
              text=True, encoding="utf-8", timeout=90)
    inspect_dex(dex)
    return package, digest


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apk", type=Path)
    parser.add_argument("--apkanalyzer", default="apkanalyzer", help="Android SDK apkanalyzer executable on the build machine.")
    args = parser.parse_args()
    try:
        name, sha = check(args.apk.resolve(), args.apkanalyzer)
    except (OSError, ValueError, ET.ParseError, subprocess.SubprocessError) as error:
        parser.exit(1, f"TV APK check failed: {error}\n")
    print(f"OK {name} SHA256 {sha}")
    print("Static APK checks only; install on a TV and launch from its home screen before acceptance.")
