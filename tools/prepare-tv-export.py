#!/usr/bin/env python3
"""Opt-in TV pilot settings on an exported Tuanjie Android Gradle project."""
import argparse
from pathlib import Path
import xml.etree.ElementTree as ET

ANDROID = "http://schemas.android.com/apk/res/android"
A = "{" + ANDROID + "}"
OLD = "com.unity3d.player.UnityPlayerActivity"
TV = "net.novaclassroom.tv.NovaTvActivity"
MAIN = "android.intent.action.MAIN"
TV_CATEGORY = "android.intent.category.LEANBACK_LAUNCHER"
SOURCE = Path(__file__).resolve().parents[1] / "android/tv-pilot"
ET.register_namespace("android", ANDROID)
ET.register_namespace("tools", "http://schemas.android.com/tools")


def named(parent, tag, name):
    for item in parent.findall(tag):
        if item.get(A + "name") == name:
            return item
    return ET.SubElement(parent, tag, {A + "name": name})


def prepare(export):
    libraries = [name for name in ("tuanjieLibrary", "unityLibrary")
                 if (export / name / "src/main/AndroidManifest.xml").is_file()]
    if len(libraries) != 1:
        raise ValueError("Expected exactly one tuanjieLibrary or unityLibrary module.")
    library = libraries[0]
    manifests = [export / module / "src/main/AndroidManifest.xml" for module in ("launcher", library)]
    if not (export / "settings.gradle").is_file() or not all(path.is_file() for path in manifests):
        raise ValueError("Expected an exported Android Gradle project with launcher and player library.")
    documents = [ET.parse(path) for path in manifests]
    roots = [doc.getroot() for doc in documents]
    apps = [root.find("application") for root in roots]
    if any(app is None for app in apps):
        raise ValueError("Missing application in exported manifest.")
    candidates = [item for app in apps for item in app.findall("activity")
                  if item.get(A + "name") in (OLD, TV)]
    if len(candidates) != 1:
        raise ValueError("Expected exactly one UnityPlayerActivity (Activity entry, not GameActivity).")
    entry = candidates[0]
    entry.set(A + "name", TV)
    entry.set(A + "exported", "true")
    entry.set(A + "screenOrientation", "landscape")
    intent = next((f for f in entry.findall("intent-filter")
                   if any(a.get(A + "name") == MAIN for a in f.findall("action"))), None)
    if intent is None:
        intent = ET.SubElement(entry, "intent-filter")
        named(intent, "action", MAIN)
        named(intent, "category", "android.intent.category.LAUNCHER")
    named(intent, "category", TV_CATEGORY)
    named(roots[0], "uses-permission", "android.permission.INTERNET")
    for feature in ("android.hardware.touchscreen", "android.software.leanback"):
        named(roots[0], "uses-feature", feature).set(A + "required", "false")
    for app in apps:
        # Pilot HTTP/WS is intentionally not a release network policy.
        app.set(A + "usesCleartextTraffic", "true")
    apps[0].set(A + "banner", "@drawable/nova_tv_banner")

    sources = [(source.name, source.read_bytes()) for source in sorted(SOURCE.glob("*.java"))]
    if len(sources) != 2:
        raise ValueError("Missing Android TV bridge sources.")
    java = export / library / "src/main/java/net/novaclassroom/tv"
    drawable = export / "launcher/src/main/res/drawable"
    java.mkdir(parents=True, exist_ok=True)
    drawable.mkdir(parents=True, exist_ok=True)
    for filename, content in sources:
        (java / filename).write_bytes(content)
    (drawable / "nova_tv_banner.xml").write_bytes((SOURCE / "nova_tv_banner.xml").read_bytes())
    for doc, path in zip(documents, manifests):
        ET.indent(doc)
        doc.write(path, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("export", type=Path)
    prepare(args.parse_args().export.resolve())
