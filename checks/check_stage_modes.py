"""Compare the same four-question classroom through three real host stage settings."""
import json
import secrets
import tempfile
from pathlib import Path

from websockets.sync.client import connect

from check_host import http, ports, running_host
from check_tv_host import prepare


def rehearse(lesson, directory, mode):
    player, admin = ports()
    admin_token = secrets.token_hex(32)
    with running_host(lesson, player, admin, admin_token, directory / (mode + ".log"), stage_mode=mode):
        code = http(admin, "/admin/room", token=admin_token)["joinCode"]
        seats = [http(player, "/v1/join", method="POST", body={"code": code}) for _ in range(2)]
        seat_tokens = [s["credential"] for s in seats]
        for token in seat_tokens:
            http(player, "/v1/ready", method="PUT", token=token, body={"ready": True})

        def frames():
            return [http(player, "/v1/snapshot", token=t) for t in seat_tokens]

        grade = []
        round_id = None
        for number, correct in enumerate((["对"], ["2"], ["2", "4"], ["B"]), start=1):
            cmd = "/admin/open" if number == 1 else "/admin/next"
            fields = {} if number == 1 else {"afterRoundId": round_id}
            round_id = http(admin, cmd, method="POST", token=admin_token,
                            body={"seconds": 30, **fields})["roundId"]
            before = frames()
            assert all(f["score"] is None and f["review"] is None for f in before)
            if mode == "tug":
                assert all(f["stage"] == {"kind": "tug", "position": -(number-1)} for f in before)
            choices = {option["text"]: option["id"] for option in before[0]["question"]["choices"]}
            picked = [choices[x] for x in correct]
            ballot = {"roundId": round_id, "requestId": f"test-{number}", "choiceIds": picked}
            for receipt in ("Accepted", "Duplicate"):
                reply = http(player, "/v1/submit", method="POST", token=seat_tokens[0], body=ballot)
                assert reply["receipt"] == receipt
            # The right seat leaves the question unanswered. Duplicate reveal cannot pull the rope twice.
            for _ in range(2):
                http(admin, "/admin/reveal", method="POST", token=admin_token, body={})
            after = frames()
            grade.append([tuple(f[k] for k in ("phase", "score", "totalScore", "submitted")) for f in after])
            assert after[0]["review"]["submittedChoiceIds"] and not after[1]["review"]["submittedChoiceIds"]
            if mode == "none":
                assert all(f["stage"] is None for f in after)
            elif mode == "classic":
                assert after[0]["stage"] == {"charge": number % 3, "streak": number,
                                              "cue": "ultimate" if number == 3 else "hit"}
            else:
                assert all(f["stage"] == {"kind": "tug", "position": -number} for f in after)
                # A fresh socket returns the same shared position, not a replayable animation command.
                with connect(f"ws://127.0.0.1:{player}/v1/events", subprotocols=["nova.v1"],
                             additional_headers={"Authorization": "Bearer " + seat_tokens[1]},
                             open_timeout=3, close_timeout=2) as ws:
                    restored = json.loads(ws.recv(timeout=3))
                    assert restored["stage"] == after[1]["stage"] and restored["seatId"] == seats[1]["seatId"]

        http(admin, "/admin/next", method="POST", token=admin_token,
             body={"afterRoundId": round_id, "seconds": 30})
        final = frames()
        assert [f["totalScore"] for f in final] == [40, 0]
        assert all(f["phase"] == "results" for f in final)
        return grade


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        directory = Path(temp)
        lesson = directory / "synthetic.lesson.host.json"
        prepare(lesson)
        plain, classic, tug = [rehearse(lesson, directory, mode) for mode in ("none", "classic", "tug")]
        assert plain == classic == tug
    print("PASS real host: identical lesson scores across no stage, classic, and tug; rope restored without replay")
