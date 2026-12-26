"""Offline export checks; optionally validate the exact upstream Noto font."""
import importlib.util
import os
import subprocess
from unittest.mock import patch
from pathlib import Path
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("export_tv_pilot", ROOT / "tools/export-tv-pilot.py")
export = importlib.util.module_from_spec(spec)
spec.loader.exec_module(export)


class TvFont(unittest.TestCase):
    def test_wrong_font_is_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "wrong.otf"
            path.write_bytes(b"not a font")
            with self.assertRaisesRegex(ValueError, "unmodified Noto"):
                export.checked_font(path)
            with path.open("wb") as stream:
                stream.truncate(export.FONT_SIZE)
            with self.assertRaisesRegex(ValueError, "locked release"):
                export.checked_font(path)

    def test_exact_copy_and_license_are_staged_in_the_temporary_project(self):
        with tempfile.TemporaryDirectory() as folder:
            base = Path(folder)
            font = base / "source.otf"
            font.write_bytes(b"font fixture")
            project = base / "UnityProject"
            destination = project / "Assets/Nova/Content/Shared/Fonts"
            destination.mkdir(parents=True)
            notice = (ROOT / "ContentSource/Noto-CJK-OFL.txt").read_bytes()
            export.stage_font(project, font, notice)
            self.assertEqual((destination / export.FONT_NAME).read_bytes(), font.read_bytes())
            bundled = (project / "Assets/StreamingAssets/NOVA-Noto-CJK-OFL.txt").read_text()
            self.assertIn(export.FONT_COPYRIGHT, bundled)
            self.assertTrue(bundled.endswith(notice.decode("utf-8")))

    def test_committed_only_export_uses_one_snapshot_without_touching_local_files(self):
        with tempfile.TemporaryDirectory() as folder:
            base = Path(folder)
            repo = base / "repo"
            repo.mkdir()
            def git(*args):
                return subprocess.check_output(["git", *args], cwd=repo, text=True).strip()
            git("init", "-q")
            (repo / "UnityProject/Assets/Nova/Content/Shared/Fonts").mkdir(parents=True)
            (repo / "UnityProject/Assets/Nova/Content/Shared/Fonts/.gitkeep").touch()
            version = repo / "UnityProject/ProjectSettings/ProjectVersion.txt"
            version.parent.mkdir()
            version.write_text("m_EditorVersion: 2022.3.62t20\n")
            (repo / "ContentSource").mkdir()
            (repo / "ContentSource/Noto-CJK-OFL.txt").write_text("license fixture")
            (repo / "tools").mkdir()
            post = repo / "tools/prepare-tv-export.py"
            post.write_text("from pathlib import Path\nimport sys\n"
                            "Path(sys.argv[1], 'bridge.txt').write_text("
                            "Path(__file__).resolve().parents[1].joinpath('android/tv-pilot/bridge.txt').read_text())\n")
            bridge = repo / "android/tv-pilot/bridge.txt"
            bridge.parent.mkdir(parents=True)
            bridge.write_text("committed bridge")
            git("add", ".")
            git("-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture")
            head = git("rev-parse", "HEAD")
            version.write_text("m_EditorVersion: unexpected local version\n")
            post.write_text("raise RuntimeError('must not run dirty helper')\n")
            bridge.write_text("uncommitted bridge")
            editor = base / "fake-editor"
            editor.write_text("#!/usr/bin/env python3\nimport os, sys\nfrom pathlib import Path\n"
                              "if '-version' in sys.argv:\n    print('2022.3.62t20.git.tuanjie/1.11/staging.13311235')\n"
                              "else:\n"
                              "    assert '2022.3.62t20' in (Path(sys.argv[sys.argv.index('-projectPath')+1]) / 'ProjectSettings/ProjectVersion.txt').read_text()\n"
                              "    Path(os.environ['NOVA_TV_EXPORT_DIR']).mkdir()\n")
            editor.chmod(0o755)
            font = base / "font.otf"
            font.write_bytes(b"fixture")
            output = base / "export"
            with patch.object(export, "ROOT", repo), patch.object(export, "checked_font", return_value=font):
                with self.assertRaisesRegex(ValueError, "--committed-only"):
                    export.run(editor, output, font)
                self.assertFalse(output.exists())
                export.run(editor, output, font, committed_only=True)
            self.assertEqual((output / "source-commit.txt").read_text().strip(), head)
            self.assertEqual((output / "gradle/bridge.txt").read_text(), "committed bridge")
            self.assertEqual(bridge.read_text(), "uncommitted bridge")
            self.assertIn("unexpected local version", version.read_text())
            self.assertIn("must not run dirty helper", post.read_text())

    @unittest.skipUnless(os.environ.get("NOVA_TEST_TV_FONT"), "real upstream font supplied separately")
    def test_upstream_font_has_pilot_and_fixture_glyphs(self):
        from fontTools.ttLib import TTFont

        path = export.checked_font(Path(os.environ["NOVA_TEST_TV_FONT"]))
        with TTFont(path) as font:
            self.assertEqual(font["name"].getDebugName(1), "Noto Sans CJK SC")
            cmap = font.getBestCmap()
            sources = list((ROOT / "UnityProject/Assets/Nova/Runtime").rglob("*.cs"))
            sources += list((ROOT / "checks/fixtures").glob("*.json"))
            text = "".join(p.read_text(encoding="utf-8") for p in sources)
            expected = {ord(c) for c in text if 0x3400 <= ord(c) <= 0x9FFF}
            expected.update(map(ord, "0123456789，。！？「」：／×"))
            self.assertGreater(len(expected), 50)
            self.assertEqual(expected - cmap.keys(), set())
            self.assertGreater(len(cmap), 40000)
            print(f"Verified {len(expected)} required glyphs; {len(cmap)} mapped glyphs total.")


if __name__ == "__main__":
    unittest.main()
