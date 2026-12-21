import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
TOOL = ROOT / "tools/import-teacher-lesson.py"
FIXTURE = ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json"
SPEC = importlib.util.spec_from_file_location("teacher_lesson", TOOL)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class LessonTests(unittest.TestCase):
    def setUp(self):
        self.legacy = json.loads(FIXTURE.read_text())

    def test_four_kinds_pick_correct_choice_ids(self):
        normalized = MODULE.normalize(self.legacy)
        self.assertEqual(normalized["scope"], "host-only")
        self.assertEqual(len(normalized["questions"]), 4)
        for q, expected in zip(normalized["questions"], [{"对"}, {"2"}, {"2", "4"}, {"B"}]):
            self.assertEqual({c["text"] for c in q["choices"] if c["id"] in q["correctChoiceIds"]}, expected)
        self.assertTrue(normalized["questions"][2]["multiple"])

    def test_keeps_referenced_picture_and_drops_other_fields(self):
        normalized = MODULE.normalize(self.legacy)
        question = normalized["questions"][3]
        self.assertEqual(normalized["images"][question["imageId"]]["mimeType"], "image/png")
        for forbidden in ("SYNTHETIC_STUDENT", "SYNTHETIC_TEAM", "SYNTHETIC_RULE", "partyHeroes"):
            self.assertNotIn(forbidden, json.dumps(normalized))

    def test_missing_image_and_bad_mime(self):
        self.legacy["deck"]["images"] = {}
        with self.assertRaisesRegex(MODULE.LessonError, "题图缺失"):
            MODULE.normalize(self.legacy)
        self.legacy["deck"]["images"]["synthetic.png"] = "data:image/svg+xml;base64,AAAA"
        with self.assertRaisesRegex(MODULE.LessonError, "仅支持"):
            MODULE.normalize(self.legacy)

    def test_wrong_option_count_and_duplicate(self):
        self.legacy["deck"]["list"][1][2] = "2"
        with self.assertRaisesRegex(MODULE.LessonError, "选项重复"):
            MODULE.normalize(self.legacy)
        self.legacy["deck"]["list"][1] = ["题", "答"]
        with self.assertRaisesRegex(MODULE.LessonError, "干扰项"):
            MODULE.normalize(self.legacy)

    def test_other_teacher_exports_rejected_explicitly(self):
        self.legacy["library"] = {"decks": [self.legacy["deck"]]}
        with self.assertRaisesRegex(MODULE.LessonError, "仅当前题库"):
            MODULE.normalize(self.legacy)

    def test_unsupported_question_type_rejected_explicitly(self):
        self.legacy["deck"]["list"][0][6] = "排序题"
        with self.assertRaisesRegex(MODULE.LessonError, "第 1 题"):
            MODULE.normalize(self.legacy)

    def test_duplicate_json_keys_rejected(self):
        with self.assertRaisesRegex(MODULE.LessonError, "重复"):
            json.loads('{"deck":{},"deck":{}}', object_pairs_hook=MODULE.object_fields)

    def test_cli_produces_host_file_and_does_not_overwrite(self):
        with tempfile.TemporaryDirectory() as path:
            out = Path(path) / "synthetic.lesson.host.json"
            cmd = [sys.executable, "-B", str(TOOL), str(FIXTURE), "--out", str(out)]
            first = subprocess.run(cmd, capture_output=True, text=True, check=True)
            self.assertIn("4 题、1 张题图", first.stdout)
            original = out.read_bytes()
            again = subprocess.run(cmd, capture_output=True, text=True)
            self.assertNotEqual(again.returncode, 0)
            self.assertEqual(original, out.read_bytes())


if __name__ == "__main__":
    unittest.main()
