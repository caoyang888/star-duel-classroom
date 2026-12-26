#!/usr/bin/env python3
"""Compare a clean Tuanjie import with the pinned GameFramework-Next core in isolation."""
import argparse
import json
from pathlib import Path
import runpy
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
STAGE = runpy.run_path(str(ROOT / "tools/check-gameframework-next.py"))
PACKAGE = "com.nova.gameframework-next-core-check"
CANARY = "NOVA_FRAMEWORK_EDITOR_PROBE_PASS"


def scaffold(project, checkout=None):
    assets = project / "Assets/Editor"
    assets.mkdir(parents=True)
    settings = project / "ProjectSettings"
    settings.mkdir()
    (settings / "ProjectVersion.txt").write_bytes(
        (ROOT / "UnityProject/ProjectSettings/ProjectVersion.txt").read_bytes())
    packages = project / "Packages"
    packages.mkdir()
    (packages / "manifest.json").write_text('{"dependencies": {}}\n', encoding="ascii")
    invoke = ""
    if checkout is not None:
        package = packages / PACKAGE
        STAGE["stage_package"](checkout, package)
        # Use the same probe source as .NET, compiled inside the package assembly.
        probe = ROOT / "checks/Nova.GameFramework.Checks/Program.cs"
        (package / "Runtime/FrameworkLifecycleProbe.cs").write_bytes(probe.read_bytes())
        (assets / "Nova.FrameworkNext.EditorProbe.asmdef").write_text(json.dumps({
            "name": "Nova.FrameworkNext.EditorProbe",
            "references": ["Nova.FrameworkNext.CoreCheck"], "includePlatforms": ["Editor"],
        }), encoding="ascii")
        invoke = "global::FrameworkLifecycleProbe.Run();"
    (assets / "NovaFrameworkEditorProbe.cs").write_text(
        f"""public static class NovaFrameworkEditorProbe
{{
    public static void Verify()
    {{
        if (!UnityEngine.Application.isBatchMode)
            throw new System.InvalidOperationException("Batch mode is required.");
        {invoke}
        UnityEngine.Debug.Log("{CANARY}");
    }}
}}
""", encoding="ascii")


def run(editor, checkout, output):
    editor = editor.resolve(strict=True)
    version = subprocess.check_output([editor, "-version"], text=True, timeout=60)
    target = STAGE["LOCK"]["targetTuanjie"]
    if not any(line.strip().split(".git.tuanjie/", 1)[0] == target for line in version.splitlines()):
        raise ValueError(f"Expected Tuanjie {target}; got {version.strip()}.")
    if subprocess.check_output(
        ["git", "status", "--porcelain", "--", "UnityProject", "Config", "tools", "checks/Nova.GameFramework.Checks"],
        cwd=ROOT,
    ).strip():
        raise ValueError("Commit probe inputs first so the report records their actual revision.")
    output = output.absolute()
    output.mkdir()
    (output / "inputs.json").write_text(json.dumps({
        "editor": version.strip(), "frameworkCommit": STAGE["LOCK"]["commit"],
        "novaCommit": subprocess.check_output(["git", "rev-parse", "HEAD"], text=True, cwd=ROOT).strip()
    }, indent=2) + "\n", encoding="utf-8")
    with tempfile.TemporaryDirectory(prefix="nova-framework-editor-") as folder:
        for name, source in (("baseline", None), ("framework-core", checkout)):
            project = Path(folder) / name
            scaffold(project, source)
            log = output / f"{name}.log"
            result = subprocess.run([editor, "-batchmode", "-nographics", "-quit", "-projectPath", project,
                                     "-executeMethod", "NovaFrameworkEditorProbe.Verify", "-logFile", log],
                                    timeout=600)
            marker = log.is_file() and CANARY in log.read_text(encoding="utf-8", errors="replace").splitlines()
            if result.returncode != 0 or not marker:
                raise RuntimeError(f"{name} failed (exit {result.returncode}, marker {marker}); see {log}")
    print("PASS Tuanjie clean import and pinned framework core lifecycle. No UI/IL2CPP built.")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("editor", type=Path, help="Already installed and licensed Tuanjie editor.")
    cli.add_argument("checkout", type=Path, help="Local GameFramework-Next checkout at the locked commit.")
    cli.add_argument("output", type=Path, help="A new report folder under an existing parent.")
    args = cli.parse_args()
    run(args.editor, args.checkout.resolve(), args.output)
