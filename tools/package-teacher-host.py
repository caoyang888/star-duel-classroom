#!/usr/bin/env python3
"""Build a small, framework-dependent teacher-host bundle; no signing or publication."""
import argparse
import os
from pathlib import Path
import subprocess
import tempfile
from zipfile import ZipFile, ZIP_DEFLATED, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "host/Nova.Host/Nova.Host.csproj"
PACKAGE_FILES = ("Nova.Host.dll", "Nova.Host.deps.json", "Nova.Host.runtimeconfig.json", "config/classroom_tbhostrules.json")


def package(destination):
    destination = destination.resolve()
    if destination.suffix != ".zip" or not destination.parent.is_dir():
        raise ValueError("Expected a .zip inside an existing output directory.")
    with tempfile.TemporaryDirectory() as staging:
        staging = Path(staging)
        subprocess.run([os.getenv("DOTNET", "dotnet"), "publish", str(PROJECT), "-c", "Release",
                        "--self-contained", "false", "-p:UseAppHost=false", "-o", str(staging)],
                       cwd=ROOT, check=True)

        files = {name: (staging / name).read_bytes() for name in PACKAGE_FILES}
        script = (ROOT / "host/windows/Start-Nova.cmd").read_text(encoding="ascii").replace("\n", "\r\n")
        files["Start-Nova.cmd"] = script.encode("ascii")
        files["Luban-LICENSE.txt"] = (ROOT / "host/Nova.Host/LubanRuntime/LICENSE").read_bytes()
        files["README.md"] = (ROOT / "docs/teacher-host.md").read_bytes()
        with ZipFile(destination, mode="x", compression=ZIP_DEFLATED) as bundle:
            for name in sorted(files):
                entry = ZipInfo(name, date_time=(2000, 1, 1, 0, 0, 0))
                entry.compress_type = ZIP_DEFLATED
                bundle.writestr(entry, files[name])
    return destination


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    print(package(parser.parse_args().output))
