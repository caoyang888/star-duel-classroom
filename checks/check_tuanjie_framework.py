"""Exercise batch-probe orchestration without claiming a real editor import."""
import importlib.util
from pathlib import Path
from types import SimpleNamespace
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("check_tuanjie_framework", ROOT / "tools/check-tuanjie-framework.py")
probe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probe)


class FrameworkEditorProbe(unittest.TestCase):
    def rehearsal(self, omit=None):
        with TemporaryDirectory() as temp:
            base = Path(temp)
            editor = base / "Editor"
            editor.touch()
            checkout = base / "locked"
            checkout.mkdir()
            runs = []

            def stage(source, package):
                self.assertEqual(source, checkout)
                (package / "Runtime").mkdir(parents=True)

            def command(args, **kwargs):
                if args[1] == "-version":
                    return probe.STAGE["LOCK"]["targetTuanjie"] + ".git.tuanjie/1.11/staging.13311235\n"
                if args[1] == "status":
                    return b""
                return "fixture-nova-revision\n"

            def editor_run(args, **kwargs):
                self.assertIn("-batchmode", args)
                self.assertIn("NovaFrameworkEditorProbe.Verify", args)
                project = args[args.index("-projectPath") + 1]
                has_core = (project / "Packages" / probe.PACKAGE).is_dir()
                self.assertEqual(has_core, project.name == "framework-core")
                if has_core:
                    core = project / "Packages" / probe.PACKAGE / "Runtime/FrameworkLifecycleProbe.cs"
                    self.assertEqual(core.read_bytes(), (ROOT / "checks/Nova.GameFramework.Checks/Program.cs").read_bytes())
                runs.append(project.name)
                log = args[args.index("-logFile") + 1]
                log.write_text(probe.CANARY + "\n" if omit != project.name else "no probe execution\n")
                return SimpleNamespace(returncode=0)

            report = base / "report"
            with (patch.dict(probe.STAGE, stage_package=stage),
                  patch.object(probe.subprocess, "check_output", command),
                  patch.object(probe.subprocess, "run", editor_run)):
                if omit:
                    with self.assertRaisesRegex(RuntimeError, rf"{omit} failed"):
                        probe.run(editor, checkout, report)
                else:
                    probe.run(editor, checkout, report)
            self.assertEqual(runs, ["baseline"] if omit == "baseline" else ["baseline", "framework-core"])
            self.assertTrue((report / "inputs.json").is_file())
            self.assertTrue((report / "baseline.log").is_file())

    def test_two_fresh_projects(self):
        self.rehearsal()

    def test_zero_exit_without_probe_does_not_pass(self):
        self.rehearsal(omit="framework-core")

    def test_baseline_failure_does_not_blame_framework(self):
        self.rehearsal(omit="baseline")


if __name__ == "__main__":
    unittest.main()
