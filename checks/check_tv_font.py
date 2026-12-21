"""Offline export checks; optionally validate the exact upstream Noto font."""
import importlib.util
import os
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
