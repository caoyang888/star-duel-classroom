#!/usr/bin/env python3
"""Run a source compatibility smoke of the pinned GameFramework-Next core."""
import argparse
import json
import os
from pathlib import Path, PurePosixPath
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
LOCK = json.loads((ROOT / "Config/gameframework-next.lock.json").read_text(encoding="utf-8"))
PATCH = ROOT / "Config/GameFrameworkPatches/0001-register-created-module-for-shutdown.patch"
PROJECT = ROOT / "checks/Nova.GameFramework.Checks/Nova.GameFramework.Checks.csproj"
DIRS = ("Base/DataStruct", "Base/EventPool", "Base/Log", "Base/ReferencePool", "Base/Variable",
        "Event", "Fsm", "Procedure")
BASE = ("GameFrameworkAction", "GameFrameworkEntry", "GameFrameworkEventArgs", "GameFrameworkException",
        "GameFrameworkLinkedList", "GameFrameworkLinkedListRange", "GameFrameworkModule",
        "GameFrameworkMultiDictionary", "IUpdateModule")
UTILITIES = ("Utility.cs", "Utility.Text.cs", "Utility.Text.ITextHelper.cs", "Utility.Marshal.cs")


def smoke(checkout):
    def git(*args):
        return subprocess.check_output(["git", "-C", str(checkout), *args])

    head = git("rev-parse", "HEAD").decode().strip()
    if head != LOCK["commit"]:
        raise ValueError(f"Expected GameFramework-Next {LOCK['commit']}, got {head}.")
    prefix = LOCK["coreRoot"] + "/"
    listing = git("ls-tree", "-r", "--name-only", head, LOCK["coreRoot"]).decode().splitlines()
    eligible = []
    for full in listing:
        if not full.startswith(prefix) or not full.endswith(".cs"):
            continue
        relative = PurePosixPath(full[len(prefix):])
        if (str(relative.parent) in DIRS or
            (str(relative.parent) == "Base" and relative.stem in BASE) or
            (str(relative.parent) == "Utility" and relative.name in UTILITIES)):
            eligible.append((full, relative))
    if len(eligible) < 30:
        raise ValueError("Missing pinned framework source.")

    with tempfile.TemporaryDirectory() as staging:
        staging = Path(staging)
        for full, relative in eligible:
            out = staging / relative
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_bytes(git("show", f"{head}:{full}"))
        command = [os.getenv("DOTNET", "dotnet"), "run", "-c", "Release",
                   "--project", str(PROJECT), f"-p:NextCore={staging}", "--"]
        subprocess.run([*command, "observe-upstream-gap"], cwd=ROOT, check=True)
        subprocess.run(["git", "apply", "--check", str(PATCH)], cwd=staging, check=True)
        subprocess.run(["git", "apply", str(PATCH)], cwd=staging, check=True)
        subprocess.run(command, cwd=ROOT, check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path)
    smoke(parser.parse_args().checkout.resolve())
