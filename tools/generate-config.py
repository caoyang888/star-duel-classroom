#!/usr/bin/env python3
"""Export the pinned Luban host/client configurations, or check checked-in artifacts."""
import argparse
import json
import os
import re
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
HOST_TABLE = "classroom_tbhostrules.json"
CLIENT_TABLES = ("classroom_tbtvtheme.json", "classroom_tbtvmode.json")
EXPECTED = {
    f"Host/{HOST_TABLE}", *(f"Client/{name}" for name in CLIENT_TABLES),
    "HostCode/HostTables.cs", "HostCode/classroom/HostRules.cs", "HostCode/classroom/TbHostRules.cs",
}


def validate_rows(host, themes, modes):
    hd, = json.loads(host)
    if (set(hd) != {"modeId", "correctPoints", "minSeats", "maxSeats", "defaultRoundSeconds"} or
            hd["modeId"] != "classroom-duel" or hd["minSeats"] > hd["maxSeats"]):
        raise ValueError("Invalid host rules or seat limits.")
    palette_keys = {"ink", "backdrop", "panel", "focus", "selected"}
    theme_ids = set()
    for row in json.loads(themes):
        if (set(row) != palette_keys | {"themeId", "titleSafePercent"} or
                not re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", row["themeId"]) or
                len(row["themeId"]) > 64 or row["themeId"] in theme_ids or
                len({row[k] for k in palette_keys}) != len(palette_keys) or
                not all(re.fullmatch(r"[0-9A-F]{6}", row[k]) for k in palette_keys)):
            raise ValueError("Invalid TV palette or duplicate theme ID.")
        theme_ids.add(row["themeId"])
    mode_ids = set()
    for row in json.loads(modes):
        if (set(row) != {"modeId", "displayName", "defaultThemeId", "alternateThemeId"} or
                not re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", row["modeId"]) or
                len(row["modeId"]) > 64 or row["modeId"] in mode_ids or
                not row["displayName"].strip() or len(row["displayName"]) > 64 or
                row["defaultThemeId"] == row["alternateThemeId"] or
                not {row["defaultThemeId"], row["alternateThemeId"]} <= theme_ids):
            raise ValueError("Invalid TV mode or missing theme reference.")
        mode_ids.add(row["modeId"])
    if hd["modeId"] not in mode_ids or len(theme_ids) > 32 or len(mode_ids) > 32:
        raise ValueError("Missing television mode for host rules or table exceeds TV size budget.")


def generate(luban, config, output, verify=False):
    config, output = config.resolve(), output.resolve()
    with tempfile.TemporaryDirectory() as temp:
        staging = Path(temp)
        common = [os.getenv("DOTNET", "dotnet"), str(luban.resolve()), "--conf", str(config / "luban.conf")]
        for target, folder in (("host", "Host"), ("client", "Client")):
            call = [*common, "-t", target, "-d", "json", "-x", f"outputDataDir={staging / folder}"]
            if target == "host":
                call += ["-c", "cs-dotnet-json", "-x", f"outputCodeDir={staging / 'HostCode'}"]
            subprocess.run(call, cwd=config, check=True)
        actual = {file.relative_to(staging).as_posix() for file in staging.rglob("*") if file.is_file()}
        if actual != EXPECTED:
            raise ValueError(f"Unexpected or missing Luban output paths: {sorted(actual ^ EXPECTED)}")
        canonical = {
            rel: ("\n".join(line.rstrip() for line in (staging / rel).read_text(encoding="utf-8-sig").splitlines())
                  .strip() + "\n").encode("utf-8")
            for rel in EXPECTED
        }
        if any(len(canonical[f"Client/{name}"]) > 16384 for name in CLIENT_TABLES):
            raise ValueError("TV table exceeds byte limit.")
        validate_rows(canonical[f"Host/{HOST_TABLE}"], *(canonical[f"Client/{name}"] for name in CLIENT_TABLES))
        existing = {f.relative_to(output).as_posix() for f in output.rglob("*") if f.is_file()}
        if existing - EXPECTED:
            raise ValueError(f"Unexpected existing files: {sorted(existing - EXPECTED)}")
        for rel, data in canonical.items():
            dest = output / rel
            if verify:
                if not dest.exists() or dest.read_bytes() != data:
                    raise ValueError(f"Stale generated artifact: {rel}")
            else:
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(data)

        if output == ROOT / "Config/Generated":
            for name in CLIENT_TABLES:
                mirror = (ROOT / "UnityProject/Assets/Nova/Content/Shared/Config/Resources/Nova" / name)
                data = canonical[f"Client/{name}"]
                if verify:
                    if not mirror.exists() or mirror.read_bytes() != data:
                        raise ValueError("TV Resource does not match the generated client table.")
                else:
                    mirror.parent.mkdir(parents=True, exist_ok=True)
                    mirror.write_bytes(data)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--luban-dll", required=True, type=Path)
    parser.add_argument("--config", default=ROOT / "Config", type=Path)
    parser.add_argument("--output", default=ROOT / "Config/Generated", type=Path)
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()
    generate(args.luban_dll, args.config, args.output, args.verify)
