"""Drive the whole synthetic four-question lesson through the real host."""
import asyncio
import hashlib
from io import BytesIO
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import urllib.request

from PIL import Image
from websockets.asyncio.client import connect

from check_host import ROOT, http, main


async def exercise(player, admin, admin_token):
    def host(path, **kwargs):
        return http(admin, "/admin/" + path, token=admin_token, **kwargs)

    def cmd(path, body, expected=200):
        return host(path, method="POST", body=body, expected=expected)

    code = host("room")["joinCode"]
    players = [http(player, "/v1/join", method="POST", body={"code": code}) for _ in range(2)]

    def player_call(seat, path, **kwargs):
        return http(player, "/v1/" + path, token=seat["credential"], **kwargs)

    def image_response(id, seat):
        r = urllib.request.Request(f"http://127.0.0.1:{player}/v1/images/{id}",
                                   headers={"Authorization": "Bearer " + seat["credential"]})
        with urllib.request.urlopen(r, timeout=2) as response:
            assert response.headers["Content-Type"] == "image/png"
            assert response.headers["X-Content-Type-Options"] == "nosniff"
            assert response.headers["Cache-Control"] == "no-store"
            return response.read()

    # Compute the expected asset ID from the original fixture's normalized pixels.
    with tempfile.TemporaryDirectory() as temp:
        pack = Path(temp) / "expected.lesson.host.json"
        subprocess.run([sys.executable, "-B", ROOT / "tools/import-teacher-lesson.py",
                        ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json", "--out", pack],
                       check=True, stdout=subprocess.DEVNULL)
        expected_image = json.loads(pack.read_text(encoding="utf-8"))["questions"][3]["imageId"]

    async def find_state(ws, seat, expected_phase, number, last_revision):
        async with asyncio.timeout(3):
            while True:
                snap = json.loads(await ws.recv())
                assert snap["revision"] > last_revision and snap["seatId"] == seat["seatId"]
                last_revision = snap["revision"]
                if snap["phase"] == expected_phase and snap["questionNumber"] == number:
                    return snap

    def start_stream(seat):
        return connect(f"ws://127.0.0.1:{player}/v1/events", subprotocols=["nova.v1"],
                       additional_headers={"Authorization": "Bearer " + seat["credential"]}, close_timeout=2)

    def submit(seat, rnd, choices, expected):
        reply = player_call(seat, "submit", method="POST", body={
            "roundId": rnd, "requestId": "answer-" + rnd, "choiceIds": choices})
        assert reply["receipt"] == expected, reply

    one, two = players
    async with start_stream(one) as a, start_stream(two) as b:
        revs = [(await find_state(ws, seat, "lobby", 0, -1))["revision"] for ws, seat in ((a, one), (b, two))]
        for seat in players:
            player_call(seat, "images/" + expected_image, expected=404)
            player_call(seat, "ready", method="PUT", body={"ready": True})
        state = cmd("open", {"seconds": 60})
        previous_round = None
        expected_totals = [0, 0]
        for number, selections in enumerate([(["对"], ["错"]), (["2"], ["2"]), (["2", "4"], ["2"]), (["B"], None)], 1):
            rnd = state["roundId"]
            assert state["questionNumber"] == number and state["questionCount"] == 4
            cmd("next", {"afterRoundId": rnd, "seconds": 60}, expected=409)
            snapshots = [await find_state(ws, seat, "question-open", number, rev)
                         for (ws, seat), rev in zip(((a, one), (b, two)), revs)]
            revs = [x["revision"] for x in snapshots]
            for index, (seat, snap, labels) in enumerate(zip(players, snapshots, selections)):
                assert snap["roundId"] == rnd and snap["score"] is None and not snap["submitted"]
                assert snap["totalScore"] == expected_totals[index] and snap["questionCount"] == 4
                assert snap["question"]["multiple"] is (number == 3)
                assert set(snap["question"]) == {"prompt", "choices", "multiple"}
                assert snap["stage"]["cue"] is None and snap["review"] is None
                by_label = {x["text"]: x["id"] for x in snap["question"]["choices"]}
                option_ids = [by_label[x] for x in labels] if labels else []
                if previous_round:
                    submit(seat, previous_round, option_ids, "WrongRound")
                    cmd("next", {"afterRoundId": previous_round, "seconds": 60}, expected=409)
                if number < 4:
                    assert snap["imageId"] is None
                    player_call(seat, "images/" + expected_image, expected=404)
                else:
                    assert snap["imageId"] == expected_image
                    http(player, "/v1/images/" + expected_image, expected=401)
                    player_call(seat, "images/not-the-current-image", expected=404)
                    image = image_response(expected_image, seat)
                    assert "image-" + hashlib.sha256(image).hexdigest() == expected_image
                    with Image.open(BytesIO(image)) as picture:
                        assert picture.size == (1, 1)
                        picture.load()
                if labels:
                    submit(seat, rnd, option_ids, "Accepted")
                    submit(seat, rnd, option_ids, "Duplicate")
                    during = player_call(seat, "snapshot")
                    assert during["score"] is None and during["stage"] == snap["stage"] and during["review"] is None
            for _ in range(2):
                cmd("reveal", {})
            expected_totals[0] += 10
            reveals = [await find_state(ws, seat, "reveal", number, rev)
                       for (ws, seat), rev in zip(((a, one), (b, two)), revs)]
            if number == 2:
                expected_totals[1] += 10
            assert [x["score"] for x in reveals] == [10, 10 if number == 2 else 0]
            assert reveals[0]["stage"] == {"charge": number % 3, "streak": number,
                                            "cue": "ultimate" if number == 3 else "hit"}
            assert reveals[1]["stage"] == [
                {"charge": 0, "streak": 0, "cue": "miss"},
                {"charge": 1, "streak": 1, "cue": "hit"},
                {"charge": 1, "streak": 0, "cue": "miss"},
                {"charge": 1, "streak": 0, "cue": "unanswered"},
            ][number - 1]
            for seat_index, revealed in enumerate(reveals):
                choices = revealed["question"]["choices"]
                by_labels = lambda expected: [choice["id"] for choice in choices if choice["text"] in expected]
                assert revealed["review"] == {
                    "correctChoiceIds": by_labels(selections[0]),
                    "submittedChoiceIds": by_labels(selections[seat_index] or []),
                }
            if number == 3:
                async with start_stream(one) as resumed:
                    assert await find_state(resumed, one, "reveal", 3, -1) == reveals[0]
            assert [x["totalScore"] for x in reveals] == expected_totals
            revs = [x["revision"] for x in reveals]
            previous_round = rnd
            state = cmd("next", {"afterRoundId": rnd, "seconds": 60})

        assert state["phase"] == "results"
        results = [await find_state(ws, seat, "results", 4, rev)
                   for (ws, seat), rev in zip(((a, one), (b, two)), revs)]
        assert [x["totalScore"] for x in results] == [40, 10]
        for seat, result in zip(players, results):
            assert result["question"] is None and result["imageId"] is None and result["stage"]["cue"] is None and result["review"] is None
            player_call(seat, "images/" + expected_image, expected=404)
        cmd("next", {"afterRoundId": previous_round, "seconds": 60}, expected=409)
        async with start_stream(one) as new_a:
            final = await find_state(new_a, one, "results", 4, -1)
            assert final == results[0]
    print("PASS: four-question progression, stale advances, totals, reveal-only combo and charge, image access, reveal/results reconnect")


if __name__ == "__main__":
    main(lambda *args: asyncio.run(exercise(*args)))
