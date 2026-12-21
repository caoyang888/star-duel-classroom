#!/usr/bin/env python3
"""Inventory trusted legacy runtime assets and optionally prepare lossless PNGs."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath

MAX_IMAGE_PIXELS = 32 * 1024 * 1024


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def members(src):
    groups = (
        ("portrait", "art/*.webp"),
        ("font-source-needed", "art/*.woff2"),
        ("cartoon-sheet", "rigs/*.webp"),
        ("atlas-definition", "rigs/*.json"),
        ("legacy-rig-code", "rigs-real/*.js"),
        ("realistic-sheet", "rigs-real/sheets/*.webp"),
        ("stage-png", "ring/*.png"),
        ("voice-mp3", "ring/voices/*.mp3"),
        ("embedded-voice", "ring/voices/*.json"),
        ("embedded-voice", "clips.json"),
        ("music-mp3", "*.mp3"),
        ("legacy-config", "nova.json"),
        ("legacy-config", "skills.json"),
    )
    seen = set()
    for category, pattern in groups:
        for source in sorted(src.glob(pattern)):
            rel = source.relative_to(src)
            key = rel.as_posix().casefold()
            if key in seen or source.is_symlink() or not source.is_file() or not source.resolve().is_relative_to(src):
                raise ValueError(f"invalid or duplicate legacy path: {rel}")
            seen.add(key)
            yield category, source, rel


def png(source, target):
    try:
        from PIL import Image
    except ImportError as err:
        raise RuntimeError("PNG conversion requires Pillow: pip install -r tools/requirements-assets.txt") from err
    with Image.open(source) as original:
        if original.format != "WEBP" or getattr(original, "n_frames", 1) != 1:
            raise ValueError(f"only static WebP is supported: {source}")
        if original.width * original.height > MAX_IMAGE_PIXELS:
            raise ValueError(f"pixel limit exceeded: {source}")
        rgba = original.convert("RGBA")
        profile = original.info.get("icc_profile")
        expected_pixels = rgba.tobytes()
        target.parent.mkdir(parents=True, exist_ok=True)
        rgba.save(target, format="PNG", **({"icc_profile": profile} if profile else {}))
        with Image.open(target) as decoded:
            if (decoded.format, decoded.size, decoded.mode, decoded.tobytes(),
                decoded.info.get("icc_profile")) != ("PNG", rgba.size, "RGBA", expected_pixels, profile):
                raise ValueError(f"round-trip pixel/alpha/profile verification failed: {source}")
        return {"width": rgba.width, "height": rgba.height, "alpha": rgba.getchannel("A").getextrema() != (255, 255)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--legacy", type=Path, required=True, help="original checkout containing src")
    parser.add_argument("--out", type=Path, required=True, help="new or empty staging folder outside src and Assets")
    parser.add_argument("--convert-webp", action="store_true", help="write verified RGBA PNGs")
    args = parser.parse_args()
    src = (args.legacy / "src").resolve(strict=True)
    out = args.out.resolve()
    if out.is_relative_to(src) or "assets" in (p.casefold() for p in out.parts):
        parser.error("staging folder must be outside legacy src and Unity Assets")
    if out.exists() and (not out.is_dir() or any(out.iterdir())):
        parser.error("staging folder must be new or empty")
    found = list(members(src))
    if not found or not any(category == "portrait" for category, *_ in found):
        parser.error("legacy checkout asset layout not found")
    out.mkdir(parents=True, exist_ok=True)
    rows = []
    for category, source, rel in found:
        row = {"source": rel.as_posix(), "category": category, "bytes": source.stat().st_size,
               "sha256": digest(source), "release_status": "review-required"}
        if source.suffix == ".webp" and args.convert_webp:
            target = PurePosixPath("png", *rel.parts).with_suffix(".png")
            path = out / target
            row["conversion"] = {"path": target.as_posix(), **png(source, path), "bytes": path.stat().st_size,
                                 "sha256": digest(path), "result": "decoded-pixel-match"}
        rows.append(row)
    report = {"schema_version": 1, "scope": "legacy runtime assets only; no classroom data", "assets": rows}
    (out / "manifest.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{len(rows)} inventoried; {sum('conversion' in row for row in rows)} PNG verified")


if __name__ == "__main__":
    main()
