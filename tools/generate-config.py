#!/usr/bin/env python3
"""Export the pinned Luban host/client configurations, or check checked-in artifacts."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
HOST_TABLE = "classroom_tbhostrules.json"
CLIENT_TABLE = "classroom_tbtvtheme.json"
EXPECTED = {
    f"Host/{HOST_TABLE}", f"Client/{CLIENT_TABLE}",
    "HostCode/HostTables.cs", "HostCode/classroom/HostRules.cs", "HostCode/classroom/TbHostRules.cs",
}


def noncanonical_rows(host, client):
    hd, = json.loads(host)
    cd, = json.loads(client)
    return (set(hd) != {"modeId", "correctPoints", "minSeats", "maxSeats", "defaultRoundSeconds"} or
            set(cd) != {"modeId", "themeId", "displayName", "titleSafePercent"} or
            hd["modeId"] != "classroom-duel" or cd["modeId"] != hd["modeId"] or
            hd["minSeats"] > hd["maxSeats"] or not cd["themeId"].strip() or not cd["displayName"].strip())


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
        if noncanonical_rows(canonical[f"Host/{HOST_TABLE}"], canonical[f"Client/{CLIENT_TABLE}"]):
            raise ValueError("Invalid cross-target modes, seat limits or published fields.")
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
            mirror = (ROOT / "UnityProject/Assets/Nova/Content/Shared/Config/Resources/Nova" / CLIENT_TABLE)
            data = canonical[f"Client/{CLIENT_TABLE}"]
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
