"""Rehearse the post-assembly validator without fabricating a TV build."""
import hashlib
import importlib.util
from pathlib import Path
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("verify", ROOT / "tools/check-tv-apk.py")
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)
MANIFEST = f"""<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="test.nova">
  <uses-feature android:name="android.software.leanback" android:required="false"/>
  <uses-feature android:name="android.hardware.touchscreen" android:required="false"/>
  <uses-permission android:name="android.permission.INTERNET"/>
  <application android:debuggable="true" android:usesCleartextTraffic="true" android:banner="@0x7f080010">
    <activity android:name="{verify.TV}" android:exported="true" android:screenOrientation="landscape">
      <intent-filter>
        <action android:name="{verify.MAIN}"/><category android:name="{verify.LEANBACK}"/>
      </intent-filter>
    </activity>
  </application>
</manifest>"""
DEX = f"C d 2 4 123 {verify.TV}\nC d 2 4 123 {verify.BRIDGE}\n"


def fails(callback, fragment):
    try:
        callback()
    except ValueError as exc:
        assert fragment in str(exc), str(exc)
    else:
        raise AssertionError(f"Accepted invalid APK evidence: {fragment}")


def main():
    with TemporaryDirectory(prefix="nova-APK ") as directory:
        apk = Path(directory, "调试 试点.apk")
        fixture = b"Synthetic analyzer fixture; not an APK."
        apk.write_bytes(fixture)
        calls = []

        def fake_analyzer(args, timeout, **kwargs):
            calls.append(args)
            if args[1:3] == ["manifest", "print"]:
                return MANIFEST.encode()
            return DEX

        assert verify.check(apk, "sdk/apkanalyzer", run=fake_analyzer) == (
            "test.nova", hashlib.sha256(fixture).hexdigest())
        assert calls == [["sdk/apkanalyzer", "manifest", "print", str(apk)],
                         ["sdk/apkanalyzer", "dex", "packages", "--defined-only", str(apk)]]
        fails(lambda: verify.check(apk.parent, "sdk/apkanalyzer", run=fake_analyzer), "assembled .apk")
    for old, new, fragment in (
        (verify.TV, "com.unity3d.player.UnityPlayerActivity", "sole TV launcher"),
        (f'<category android:name="{verify.LEANBACK}"/>',
         f'</intent-filter><intent-filter><category android:name="{verify.LEANBACK}"/>', "sole TV launcher"),
        ('android:exported="true"', 'android:exported="false"', "enabled"),
        ('android:screenOrientation="landscape"', 'android:screenOrientation="portrait"', "landscape"),
        ('android:banner="@0x7f080010"', "", "banner resource"),
        ('android:name="android.hardware.touchscreen" android:required="false"',
         'android:name="android.hardware.touchscreen" android:required="true"', "touchscreen"),
        ("android.permission.INTERNET", "other", "permission"),
        ('android:debuggable="true"', 'android:debuggable="false"', "debug classroom"),
        ('package="test.nova"', 'package="test.nova" split="config.arm64_v8a"', "split"),
    ):
        fails(lambda: verify.inspect_manifest(MANIFEST.replace(old, new)), fragment)
    fails(lambda: verify.inspect_dex(DEX.replace("C d 2 4 123 " + verify.BRIDGE,
                                                "C r 0 1 0 " + verify.BRIDGE)), verify.BRIDGE)
    print("PASS assembled APK checker, analyzer orchestration and failure fixtures (no physical build)")


if __name__ == "__main__":
    main()
