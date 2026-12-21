"""Build separately, then run the C# TV client against a full-size synthetic host lesson."""
import base64
import io
import json
import os
import subprocess
import sys
from pathlib import Path
import secrets
import tempfile
import time

from PIL import Image, ImageDraw

from check_host import ROOT, main, ports, running_host


def prepare(lesson):
    fixture = ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json"
    original = json.loads(fixture.read_text(encoding="utf-8"))
    with Image.new("RGB", (1920, 1080), (35, 71, 109)) as image:
        draw = ImageDraw.Draw(image)
        for i, shade in enumerate(((233, 221, 197), (233, 105, 65), (255, 237, 105), (93, 194, 181))):
            x, y = 72 + (i % 2) * 912, 210 + (i // 2) * 416
            draw.rectangle((x, y, x + 790, y + 300), fill=shade)
            draw.text((x + 32, y + 32), "ABCD"[i], fill="black")
        image_bytes = io.BytesIO()
        image.save(image_bytes, format="PNG")
    original["deck"]["images"]["synthetic.png"] = "data:image/png;base64," + base64.b64encode(
        image_bytes.getvalue()).decode("ascii")
    supplied = lesson.with_name("source.json")
    supplied.write_text(json.dumps(original, ensure_ascii=False), encoding="utf-8")
    subprocess.run([sys.executable, "-B", ROOT / "tools/import-teacher-lesson.py", supplied, "--out", lesson],
                   check=True)


def exercise(player, admin, admin_token, mode="host"):
    subprocess.run([os.environ.get("DOTNET", "dotnet"), "run", "--no-build", "-c", "Release",
                    "--project", "checks/Nova.Television.Checks", "--", mode, str(player), str(admin)],
                   cwd=ROOT, check=True, timeout=35, env={**os.environ, "NOVA_ADMIN_TOKEN": admin_token})


def restart():
    admin_token = secrets.token_hex(32)
    player, admin = ports()
    with tempfile.TemporaryDirectory() as folder:
        work = Path(folder)
        lesson = work / "synthetic.lesson.host.json"
        prepare(lesson)
        marker = work / "joined"
        log = work / "television.log"
        with log.open("w+") as output:
            client = None
            try:
                with running_host(lesson, player, admin, admin_token, work / "first.log") as host:
                    client = subprocess.Popen(
                        [os.environ.get("DOTNET", "dotnet"), "run", "--no-build", "-c", "Release",
                         "--project", "checks/Nova.Television.Checks", "--",
                         "restart", str(player), str(admin), str(marker)],
                        cwd=ROOT, env={**os.environ, "NOVA_ADMIN_TOKEN": admin_token},
                        stdout=output, stderr=subprocess.STDOUT)
                    deadline = time.monotonic() + 15
                    while not marker.exists():
                        if client.poll() is not None or time.monotonic() > deadline:
                            raise RuntimeError("Client did not join first room.")
                        time.sleep(.05)
                    host.kill()
                    host.wait(5)
                with running_host(lesson, player, admin, admin_token, work / "replacement.log"):
                    if client.wait(timeout=25) != 0:
                        raise RuntimeError("Client failed restart/rejoin scenario.")
                output.seek(0)
                print(output.read().strip())
            except Exception:
                output.seek(0)
                print(output.read(), file=sys.stderr)
                raise
            finally:
                if client is not None and client.poll() is None:
                    client.kill()
                    client.wait(5)


if __name__ == "__main__":
    main(exercise, prepare)
    main(lambda *args: exercise(*args, mode="controller"), prepare)
    restart()
    main(lambda *args: exercise(*args, mode="capacity"), prepare)
