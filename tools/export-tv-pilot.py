#!/usr/bin/env python3
"""Export a committed NOVA TV pilot with an already installed Tuanjie editor."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parents[1]


FONT_NAME = "NotoSansCJKsc-Regular.otf"
FONT_SIZE = 16437364
FONT_SHA256 = "2c76254f6fc379fddfce0a7e84fb5385bb135d3e399294f6eeb6680d0365b74b"
FONT_COPYRIGHT = "Copyright 2014–2021 Adobe (http://www.adobe.com/)."


def checked_font(path):
    path = path.resolve(strict=True)
    if not path.is_file() or path.stat().st_size != FONT_SIZE:
        raise ValueError("Provide the unmodified Noto Sans CJK SC Regular OTF from Sans2.004.")
    with path.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != FONT_SHA256:
            raise ValueError("The supplied Noto font does not match the locked release.")
    return path


def stage_font(project, font, notice):
    assets = project / "Assets"
    destination = assets / "Nova/Content/Shared/Fonts" / FONT_NAME
    shutil.copyfile(font, destination)
    (assets / "StreamingAssets").mkdir(exist_ok=True)
    (assets / "StreamingAssets/NOVA-Noto-CJK-OFL.txt").write_text(
        FONT_COPYRIGHT + "\n\n" + notice.decode("utf-8"), encoding="utf-8", newline="\n"
    )


def select_source(committed_only):
    dirty = subprocess.check_output(
        ["git", "status", "--porcelain", "--", "UnityProject", "android", "tools",
         "ContentSource/Noto-CJK-OFL.txt"], cwd=ROOT, text=True)
    if dirty and not committed_only:
        raise ValueError("Commit intended changes or use --committed-only to export HEAD without local changes.")
    if dirty:
        print("Exporting committed HEAD only; local changes will NOT be included or modified.", file=sys.stderr)
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True, cwd=ROOT).strip()
    return head


def run(editor, output, font, committed_only=False):
    font = checked_font(font)
    editor = editor.resolve(strict=True)
    output = output.absolute()
    if output.exists() or output.is_symlink() or not output.parent.is_dir():
        raise ValueError("Use a new output directory under an existing parent.")
    head = select_source(committed_only)
    expected = subprocess.check_output(
        ["git", "show", f"{head}:UnityProject/ProjectSettings/ProjectVersion.txt"],
        text=True, cwd=ROOT).splitlines()[0].split(": ", 1)[1]
    version = subprocess.check_output([editor, "-version"], text=True, timeout=60)
    if not any(line.strip().split(".git.tuanjie/", 1)[0] == expected for line in version.splitlines()):
        raise ValueError(f"Expected Tuanjie {expected}; got {version.strip()}.")

    output.mkdir()
    (output / "source-commit.txt").write_text(head + "\n", encoding="ascii")
    notice = subprocess.check_output(
        ["git", "show", f"{head}:ContentSource/Noto-CJK-OFL.txt"], cwd=ROOT
    )
    (output / "bundled-font.txt").write_text(f"{FONT_NAME} SHA256 {FONT_SHA256}\n", encoding="ascii")
    gradle = output / "gradle"
    with tempfile.TemporaryDirectory(prefix="nova-tv-") as temp:
        archive = Path(temp) / "project.tar"
        subprocess.run(["git", "archive", "--format=tar", "-o", str(archive), head, "UnityProject", "tools/prepare-tv-export.py", "android/tv-pilot"],
                       cwd=ROOT, check=True)
        with tarfile.open(archive) as bundle:
            bundle.extractall(temp, filter="data")
        stage_font(Path(temp) / "UnityProject", font, notice)
        subprocess.run([editor, "-batchmode", "-nographics", "-quit", "-projectPath",
                        Path(temp) / "UnityProject", "-buildTarget", "Android", "-executeMethod",
                        "CreateClassroomPilot.ExportAndroidGradle", "-logFile", output / "tuanjie-export.log"],
                       env={**os.environ, "NOVA_TV_EXPORT_DIR": str(gradle)}, check=True)
        subprocess.run([sys.executable, "-B", Path(temp) / "tools/prepare-tv-export.py", gradle], check=True)
    print(f"Prepared debug Gradle project: {gradle}. No APK has been built.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("editor", type=Path, help="Executable of the installed, licensed Tuanjie editor.")
    parser.add_argument("output", type=Path)
    parser.add_argument("--font", required=True, type=Path,
                        help="Local, unmodified Noto Sans CJK SC Regular OTF (Sans2.004); no automatic download.")
    parser.add_argument("--committed-only", action="store_true",
                        help="Explicitly export HEAD, leaving local changes (including Unity-generated files) untouched.")
    args = parser.parse_args()
    run(args.editor, args.output, args.font, args.committed_only)
