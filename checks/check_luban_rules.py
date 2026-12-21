"""Regenerate real Luban artifacts, then verify changed rules in the live host."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from check_host import ROOT, http, main

TABLE = "classroom_tbhostrules.json"


def behavior(player, admin, admin_token):
    def teacher(path, **kwargs):
        return http(admin, "/admin/" + path, token=admin_token, **kwargs)

    code = teacher("room")["joinCode"]
    def join(**kwargs):
        return http(player, "/v1/join", method="POST", body={"code": code}, **kwargs)
    def ready(seat):
        http(player, "/v1/ready", method="PUT", token=seat["credential"], body={"ready": True})

    seats = [join(), join()]
    for seat in seats:
        ready(seat)
    teacher("open", method="POST", body={"seconds": 20}, expected=409)
    third = join()
    ready(third)
    join(expected=409)
    rnd = teacher("open", method="POST", body={"seconds": 20})["roundId"]
    token = seats[0]["credential"]
    frame = http(player, "/v1/snapshot", token=token)
    picked = next(x["id"] for x in frame["question"]["choices"] if x["text"] == "对")
    http(player, "/v1/submit", method="POST", token=token,
         body={"roundId": rnd, "requestId": "rules-test", "choiceIds": [picked]})
    teacher("reveal", method="POST", body={})
    assert http(player, "/v1/snapshot", token=token)["score"] == 17
    print("PASS generated host rules enforced 3-seat minimum and maximum and awarded 17 points")


def run(luban):
    cmd = [sys.executable, "-B", ROOT / "tools/generate-config.py", "--luban-dll", luban]
    subprocess.run([*cmd, "--verify"], check=True, stdout=subprocess.DEVNULL)
    with tempfile.TemporaryDirectory() as folder:
        target = Path(folder)
        config = target / "Config"
        shutil.copytree(ROOT / "Config", config, ignore=shutil.ignore_patterns("Generated"))
        source = config / "Data/classroom-rules.json"
        rules = json.loads(source.read_text(encoding="utf-8"))
        rules.update(correctPoints=17, minSeats=3, maxSeats=3, defaultRoundSeconds=9)
        source.write_text(json.dumps(rules), encoding="utf-8")
        output = target / "Generated"
        subprocess.run([*cmd, "--config", config, "--output", output], check=True, stdout=subprocess.DEVNULL)
        table = output / "Host" / TABLE
        assert json.loads(table.read_text(encoding="utf-8"))[0]["defaultRoundSeconds"] == 9
        previous = os.environ.get("NOVA_RULES_FILE")
        os.environ["NOVA_RULES_FILE"] = str(table)
        try:
            main(behavior)
        finally:
            if previous is None:
                del os.environ["NOVA_RULES_FILE"]
            else:
                os.environ["NOVA_RULES_FILE"] = previous

        rules.update(minSeats=4, maxSeats=3)
        source.write_text(json.dumps(rules), encoding="utf-8")
        denied = subprocess.run([*cmd, "--config", config, "--output", output], capture_output=True, text=True)
        assert denied.returncode != 0 and "seat limits" in denied.stderr
        assert json.loads(table.read_text(encoding="utf-8"))[0]["minSeats"] == 3

        rules.update(minSeats=3, maxSeats=3)
        source.write_text(json.dumps(rules), encoding="utf-8")
        mode_file = config / "Data/tv-mode/classroom-duel.json"
        mode = json.loads(mode_file.read_text(encoding="utf-8"))
        mode.update(modeId="fixture-mode", displayName="复用主题")
        (mode_file.parent / "fixture-mode.json").write_text(json.dumps(mode), encoding="utf-8")
        subprocess.run([*cmd, "--config", config, "--output", output], check=True, stdout=subprocess.DEVNULL)
        tv_modes = output / "Client/classroom_tbtvmode.json"
        prior = tv_modes.read_bytes()
        actual = {row["modeId"]: row for row in json.loads(prior)}
        assert actual["fixture-mode"]["alternateThemeId"] == actual["classroom-duel"]["alternateThemeId"]
        mode.update(alternateThemeId="missing-theme")
        (mode_file.parent / "fixture-mode.json").write_text(json.dumps(mode), encoding="utf-8")
        denied = subprocess.run([*cmd, "--config", config, "--output", output], capture_output=True, text=True)
        assert denied.returncode != 0 and "missing theme reference" in denied.stderr
        assert tv_modes.read_bytes() == prior
        print("PASS a second mode reuses the same theme; dangling references fail before overwriting export")


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("--luban-dll", type=Path, required=True)
    run(args.parse_args().luban_dll)
