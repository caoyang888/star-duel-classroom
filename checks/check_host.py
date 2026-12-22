"""Start the real development host and drive two synthetic HTTP seats."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]


def ports():
    with socket.socket() as a, socket.socket() as b:
        a.bind(("127.0.0.1", 0))
        b.bind(("127.0.0.1", 0))
        return [a.getsockname()[1], b.getsockname()[1]]


def http(port, path, *, method="GET", body=None, token=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    request = Request(f"http://127.0.0.1:{port}{path}", data=None if body is None else json.dumps(body).encode(),
                      method=method, headers=headers)
    try:
        response = urlopen(request, timeout=2)
    except HTTPError as err:
        response = err
    with response:
        payload = response.read()
        if response.status != expected:
            raise RuntimeError(f"{method} {path}: got {response.status}, expected {expected}")
        return json.loads(payload) if payload else None


def exercise(player, admin, admin_token):
    http(player, "/admin/room", token=admin_token, expected=404)
    http(admin, "/admin/room", expected=401)
    http(admin, "/v1/snapshot", token=admin_token, expected=404)
    code = http(admin, "/admin/room", token=admin_token)["joinCode"]
    http(player, "/v1/join", method="POST", body={"code": "invalid"}, expected=401)
    first, second = [http(player, "/v1/join", method="POST", body={"code": code}) for _ in range(2)]
    assert first["seatId"] != second["seatId"] and first["credential"] != second["credential"]
    http(admin, "/admin/open", method="POST", token=admin_token, body={"seconds": 30}, expected=409)
    for seat in (first, second):
        http(player, "/v1/ready", method="PUT", token=seat["credential"], body={"ready": True})
    rnd = http(admin, "/admin/open", method="POST", token=admin_token, body={"seconds": 30})["roundId"]
    snap = http(player, "/v1/snapshot", token=first["credential"])
    assert snap["score"] is None and snap["phase"] == "question-open"
    assert set(snap["question"]) == {"prompt", "choices", "multiple"}
    assert all(set(choice) == {"id", "text"} for choice in snap["question"]["choices"])
    lookup = {x["text"]: x["id"] for x in snap["question"]["choices"]}
    for seat, label, score in [(first, "对", 10), (second, "错", 0)]:
        msg = {"roundId": rnd, "requestId": "answer1", "choiceIds": [lookup[label]]}
        for want in ("Accepted", "Duplicate"):
            reply = http(player, "/v1/submit", method="POST", token=seat["credential"], body=msg)
            assert reply["receipt"] == want
        seat["expected"] = score
    http(admin, "/admin/reveal", method="POST", token=admin_token, body={})
    for seat in (first, second):
        snap = http(player, "/v1/snapshot", token=seat["credential"])
        assert snap["phase"] == "reveal" and snap["score"] == seat["expected"] and snap["seatId"] == seat["seatId"]
    print("PASS: two HTTP seats joined, readied, answered, retried, revealed and read their own scores")


@contextmanager
def running_host(lesson, player, admin, admin_token, log_path, *, stage_mode="classic"):
    env = {**os.environ, "NOVA_ADMIN_TOKEN": admin_token, "NOVA_PLAYER_BIND": "127.0.0.1",
           "NOVA_PLAYER_PORT": str(player), "NOVA_ADMIN_PORT": str(admin), "NOVA_STAGE_MODE": stage_mode}
    with log_path.open("w+") as log:
        # Use the same managed DLL as the Windows bundle.
        assembly = ROOT / "host/Nova.Host/bin/Release/net10.0/Nova.Host.dll"
        host = subprocess.Popen([os.environ.get("DOTNET", "dotnet"), str(assembly), str(lesson)],
                                cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            for _ in range(100):
                if host.poll() is not None:
                    raise RuntimeError("Host stopped before health check")
                try:
                    http(player, "/health")
                    break
                except URLError:
                    time.sleep(.1)
            else:
                raise RuntimeError("Host was not ready after ten seconds")
            yield host
        except Exception:
            log.seek(0)
            print(log.read(), file=sys.stderr)
            raise
        finally:
            if host.poll() is None:
                host.terminate()
                try:
                    host.wait(10)
                except subprocess.TimeoutExpired:
                    host.kill()
                    host.wait()


def main(run=exercise, prepare=None):
    admin_token = secrets.token_hex(32)
    player, admin = ports()
    with tempfile.TemporaryDirectory() as directory:
        lesson = Path(directory) / "synthetic.lesson.host.json"
        if prepare is None:
            prepare = lambda lesson: subprocess.run([sys.executable, "-B", str(ROOT / "tools/import-teacher-lesson.py"),
                        str(ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json"), "--out", str(lesson)], check=True)
        prepare(lesson)
        with running_host(lesson, player, admin, admin_token, Path(directory) / "host.log"):
            run(player, admin, admin_token)


if __name__ == "__main__":
    main()
