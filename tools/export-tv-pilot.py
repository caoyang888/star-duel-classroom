#!/usr/bin/env python3
"""Export a committed NOVA TV pilot with an already installed Tuanjie editor."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def run(editor, output):
    editor = editor.resolve(strict=True)
    output = output.absolute()
    if output.exists() or output.is_symlink() or not output.parent.is_dir():
        raise ValueError("Use a new output directory under an existing parent.")
    if subprocess.check_output(["git", "status", "--porcelain", "--", "UnityProject", "android", "tools"],
                               cwd=ROOT).strip():
        raise ValueError("Commit intended UnityProject, Android and tool changes before exporting.")
    expected = (ROOT / "UnityProject/ProjectSettings/ProjectVersion.txt").read_text().splitlines()[0].split(": ", 1)[1]
    version = subprocess.check_output([editor, "-version"], text=True, timeout=60)
    if expected not in version.splitlines():
        raise ValueError(f"Expected Tuanjie {expected}; got {version.strip()}.")

    output.mkdir()
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True, cwd=ROOT).strip()
    (output / "source-commit.txt").write_text(head + "\n", encoding="ascii")
    gradle = output / "gradle"
    with tempfile.TemporaryDirectory(prefix="nova-tv-") as temp:
        archive = Path(temp) / "project.tar"
        subprocess.run(["git", "archive", "--format=tar", "-o", str(archive), head, "UnityProject"],
                       cwd=ROOT, check=True)
        with tarfile.open(archive) as bundle:
            bundle.extractall(temp, filter="data")
        subprocess.run([editor, "-batchmode", "-nographics", "-quit", "-projectPath",
                        Path(temp) / "UnityProject", "-buildTarget", "Android", "-executeMethod",
                        "CreateClassroomPilot.ExportAndroidGradle", "-logFile", output / "tuanjie-export.log"],
                       env={**os.environ, "NOVA_TV_EXPORT_DIR": str(gradle)}, check=True)
    subprocess.run([sys.executable, "-B", ROOT / "tools/prepare-tv-export.py", gradle], check=True)
    print(f"Prepared debug Gradle project: {gradle}. No APK has been built.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("editor", type=Path, help="Executable of the installed, licensed Tuanjie editor.")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    run(args.editor, args.output)
