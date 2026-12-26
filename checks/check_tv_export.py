import importlib.util
from pathlib import Path
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("prepare_tv_export", ROOT / "tools/prepare-tv-export.py")
patch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(patch)

LAUNCHER = """<manifest xmlns:android="http://schemas.android.com/apk/res/android">
    <application android:label="Classroom"/>
</manifest>"""
LIBRARY = """<manifest xmlns:android="http://schemas.android.com/apk/res/android">
    <application>
       <activity android:name="com.unity3d.player.UnityPlayerActivity" android:configChanges="orientation">
          <intent-filter><action android:name="android.intent.action.MAIN"/>
          <category android:name="android.intent.category.LAUNCHER"/></intent-filter>
          <meta-data android:name="unityplayer.UnityActivity" android:value="true"/>
       </activity>
    </application>
</manifest>"""


class TvExport(unittest.TestCase):
    def fixture(self, root, library=LIBRARY, module="unityLibrary"):
        (root / "settings.gradle").touch()
        result = []
        for name, content in [("launcher", LAUNCHER), (module, library)]:
            manifest = root / name / "src/main/AndroidManifest.xml"
            manifest.parent.mkdir(parents=True)
            manifest.write_text(content, encoding="utf-8")
            result.append(manifest)
        return result

    def test_compose_without_losing_unity_settings(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            launcher, library = self.fixture(root)
            patch.prepare(root)
            a = patch.A
            launch = patch.ET.parse(launcher).getroot()
            activity = patch.ET.parse(library).find("application/activity")
            self.assertEqual(activity.get(a + "name"), patch.TV)
            self.assertEqual(activity.get(a + "screenOrientation"), "landscape")
            self.assertEqual(activity.get(a + "configChanges"), "orientation")
            self.assertEqual(activity.find("meta-data").get(a + "name"), "unityplayer.UnityActivity")
            self.assertEqual(launch.find("application").get(a + "label"), "Classroom")
            self.assertEqual(launch.find("application").get(a + "banner"), "@drawable/nova_tv_banner")
            self.assertEqual(launch.find("uses-permission").get(a + "name"), "android.permission.INTERNET")
            categories = {item.get(a + "name") for item in activity.findall("intent-filter/category")}
            self.assertEqual(categories, {patch.TV_CATEGORY, "android.intent.category.LAUNCHER"})
            self.assertTrue((root / "unityLibrary/src/main/java/net/novaclassroom/tv/NovaTvActivity.java").is_file())
            self.assertTrue((root / "launcher/src/main/res/drawable/nova_tv_banner.xml").is_file())
            baseline = launcher.read_bytes(), library.read_bytes()
            patch.prepare(root)
            self.assertEqual(baseline, (launcher.read_bytes(), library.read_bytes()))

    def test_real_tuanjie_library_layout(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            launcher, library = self.fixture(root, module="tuanjieLibrary")
            patch.prepare(root)
            self.assertTrue((root / "tuanjieLibrary/src/main/java/net/novaclassroom/tv/NovaTvActivity.java").is_file())
            activity = patch.ET.parse(library).find("application/activity")
            self.assertEqual(activity.get(patch.A + "name"), patch.TV)
            self.assertFalse((root / "unityLibrary").exists())

    def test_wrong_activity_leaves_export_intact(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            manifests = self.fixture(root, LIBRARY.replace("UnityPlayerActivity", "UnityPlayerGameActivity"))
            baseline = [path.read_bytes() for path in manifests]
            with self.assertRaises(ValueError):
                patch.prepare(root)
            self.assertEqual(baseline, [path.read_bytes() for path in manifests])


if __name__ == "__main__":
    unittest.main()
