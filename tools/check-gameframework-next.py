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


def read_core(checkout):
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

    license_text = git("show", f"{head}:LICENSE")
    return {relative: git("show", f"{head}:{full}") for full, relative in eligible}, license_text


def write_core(destination, files):
    for relative, data in files.items():
        out = destination / relative
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(data)


def apply_patch(destination):
    # Do not let Git discover the NOVA checkout when staging is below artifacts/.
    env = {**os.environ, "GIT_CEILING_DIRECTORIES": str(destination.parent)}
    subprocess.run(["git", "apply", "--check", str(PATCH)], cwd=destination, env=env, check=True)
    subprocess.run(["git", "apply", str(PATCH)], cwd=destination, env=env, check=True)


def compile_core(staging, *args):
    subprocess.run([os.getenv("DOTNET", "dotnet"), "run", "-c", "Release", "--project", str(PROJECT),
                    f"-p:NextCore={staging}", "--", *args], cwd=ROOT, check=True)


def stage_package(checkout, output):
    if output.exists() or output.is_symlink() or not output.parent.is_dir():
        raise ValueError("Package output must be a new path under an existing directory.")
    files, license_text = read_core(checkout)
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        package = Path(temp) / "package"
        package.mkdir()
        runtime = package / "Runtime"
        write_core(runtime, files)
        apply_patch(runtime)
        (package / "LICENSE.md").write_bytes(license_text)
        (package / "NOTICE.md").write_text(
            f"Source: {LOCK['repository']} at {LOCK['commit']}.\n"
            f"Contains selected engine-independent framework sources; NOVA applies {PATCH.name}.\n"
            "Compatibility fixture only. No Unity UI, YooAsset, UniTask, or hot-update integration.\n",
            encoding="utf-8")
        (package / "package.json").write_text(json.dumps({
            "name": "com.nova.gameframework-next-core-check", "version": "0.1.0",
            "displayName": "NOVA GameFramework-Next Core Check", "unity": "2022.3",
            "description": "Isolated GameFramework-Next lifecycle compatibility fixture.",
            "license": "MIT",
        }, indent=2) + "\n", encoding="utf-8")
        (runtime / "Nova.FrameworkNext.CoreCheck.asmdef").write_text(json.dumps({
            "name": "Nova.FrameworkNext.CoreCheck", "autoReferenced": False, "noEngineReferences": True,
        }, indent=2) + "\n", encoding="utf-8")
        # Validate the package source itself before making it available for any editor import.
        compile_core(runtime)
        if output.exists() or output.is_symlink():
            raise ValueError("Package output appeared during validation.")
        package.rename(output)
        print(f"Generated isolated UPM package: {output} ({len(files)} pinned C# files)")


def smoke(checkout):
    files, _ = read_core(checkout)
    with tempfile.TemporaryDirectory() as staging:
        staging = Path(staging)
        write_core(staging, files)
        compile_core(staging, "observe-upstream-gap")
        apply_patch(staging)
        compile_core(staging)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path)
    parser.add_argument("--stage-package", type=Path, help="Create an isolated UPM package at a new output path.")
    args = parser.parse_args()
    if args.stage_package is None:
        smoke(args.checkout.resolve())
    else:
        stage_package(args.checkout.resolve(), args.stage_package.absolute())
