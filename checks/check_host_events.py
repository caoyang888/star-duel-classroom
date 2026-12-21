"""Real two-seat WebSocket smoke test; uses the same synthetic lesson as HTTP."""
import asyncio
import json

from websockets.asyncio.client import connect
from websockets.exceptions import InvalidStatus

from check_host import http, main


async def exercise(player, admin, admin_token):
    url = f"ws://127.0.0.1:{player}/v1/events"
    code = http(admin, "/admin/room", token=admin_token)["joinCode"]
    one, two = [http(player, "/v1/join", method="POST", body={"code": code}) for _ in range(2)]

    def stream(seat=None, *, protocols=("nova.v1",), origin=None, endpoint=url):
        headers = {"Authorization": f"Bearer {seat['credential']}"} if seat else None
        return connect(endpoint, subprotocols=protocols, origin=origin,
                       additional_headers=headers, open_timeout=2, close_timeout=2)

    async def denied(socket, status):
        try:
            async with socket:
                raise AssertionError("Unexpected upgrade")
        except InvalidStatus as error:
            assert error.response.status_code == status, error

    async def read(ws, seat, *, phase, after=-1, wait=2):
        snapshot = json.loads(await asyncio.wait_for(ws.recv(), wait))
        assert snapshot["protocolVersion"] == 1 and snapshot["roomId"] == seat["roomId"]
        assert snapshot["seatId"] == seat["seatId"] and snapshot["revision"] > after
        assert snapshot["phase"] == phase, snapshot
        return snapshot

    await denied(stream(), 401)
    await denied(stream(one, protocols=("nova.v2",)), 400)
    await denied(stream(one, origin="https://example.invalid"), 403)
    await denied(stream(one, endpoint=f"ws://127.0.0.1:{admin}/v1/events"), 404)

    async with stream(one) as a, stream(two) as b:
        assert a.subprotocol == b.subprotocol == "nova.v1"
        initial = await read(a, one, phase="lobby")
        assert (await read(b, two, phase="lobby"))["revision"] == initial["revision"]

        def ready(seat):
            http(player, "/v1/ready", method="PUT", token=seat["credential"], body={"ready": True})

        ready(one)
        async def drain_lobby_update():
            assert (await read(a, one, phase="lobby", after=initial["revision"]))["ready"]
            assert not (await read(b, two, phase="lobby", after=initial["revision"]))["ready"]
        await drain_lobby_update()
        ready(two)
        await read(a, one, phase="lobby")
        assert (await read(b, two, phase="lobby"))["ready"]

        rnd = http(admin, "/admin/open", method="POST", token=admin_token, body={"seconds": 5})["roundId"]
        opened = await read(a, one, phase="question-open", after=initial["revision"])
        other = await read(b, two, phase="question-open", after=initial["revision"])
        assert opened["revision"] == other["revision"]
        assert opened["score"] is None and not opened["submitted"]
        assert set(opened["question"]) == {"prompt", "choices", "multiple"}
        assert all(set(choice) == {"id", "text"} for choice in opened["question"]["choices"])
        opts = {x["text"]: x["id"] for x in opened["question"]["choices"]}

        def submit(seat, answer, request="answer1", round_id=rnd):
            return http(player, "/v1/submit", method="POST", token=seat["credential"], body={
                "roundId": round_id, "requestId": request, "choiceIds": [opts[answer]]})["receipt"]

        assert submit(one, "对") == "Accepted"
        accepted = await read(a, one, phase="question-open", after=opened["revision"])
        assert accepted["submitted"] and accepted["score"] is None and accepted["review"] is None
        assert not (await read(b, two, phase="question-open", after=other["revision"]))["submitted"]
        await a.close()
        async with stream(one) as rejoined:
            caught_up = await read(rejoined, one, phase="question-open", after=opened["revision"])
            assert caught_up["revision"] == accepted["revision"] and caught_up["submitted"]
            assert submit(one, "对") == "Duplicate"
            assert submit(one, "错") == "ConflictingRetry"
            assert submit(two, "错", round_id="stale") == "WrongRound"
            assert submit(two, "错") == "Accepted"
            second_answered = await read(b, two, phase="question-open", after=accepted["revision"])
            assert second_answered["revision"] == accepted["revision"] + 1
            await read(rejoined, one, phase="question-open", after=accepted["revision"])

            # No teacher reveal or HTTP snapshot to advance the expired round.
            reveal_a, reveal_b = await asyncio.gather(
                read(rejoined, one, phase="reveal", after=second_answered["revision"], wait=7),
                read(b, two, phase="reveal", after=second_answered["revision"], wait=7),
            )
            assert reveal_a["revision"] == reveal_b["revision"] == second_answered["revision"] + 1
            assert (reveal_a["score"], reveal_b["score"]) == (10, 0)
            assert reveal_a["review"] == {"correctChoiceIds": [opts["对"]], "submittedChoiceIds": [opts["对"]]}
            assert reveal_b["review"] == {"correctChoiceIds": [opts["对"]], "submittedChoiceIds": [opts["错"]]}
            assert submit(one, "对") == "Duplicate"
            assert http(player, "/v1/snapshot", token=one["credential"]) == reveal_a
    print("PASS: denied upgrades, live revisions, private scores, deadline reveal, seat reconnect and idempotent retry")


if __name__ == "__main__":
    main(lambda *args: asyncio.run(exercise(*args)))
