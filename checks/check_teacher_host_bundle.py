"""Verify the produced archive and play a room through the actual teacher console."""
import argparse
from ipaddress import IPv4Address
import socket
import os
from pathlib import Path
from queue import Queue
import re
import subprocess
import sys
import tempfile
from threading import Thread
from zipfile import ZipFile

from websockets.exceptions import ConnectionClosed
from websockets.sync.client import connect

from check_host import ROOT, http, ports


def check(output=None):
    dotnet = os.getenv("DOTNET", "dotnet")
    with tempfile.TemporaryDirectory(prefix="NOVA 教师试点 ") as work:
        work = Path(work)
        bundle = output.resolve() if output is not None else work / "Nova Teacher.zip"
        subprocess.run([sys.executable, "-B", ROOT / "tools/package-teacher-host.py", bundle], check=True)
        dest = work / "解压主机"
        with ZipFile(bundle) as archive:
            assert set(archive.namelist()) == {
                "Nova.Host.dll", "Nova.Host.deps.json", "Nova.Host.runtimeconfig.json", "Start-Nova.cmd", "README.md",
                "config/classroom_tbhostrules.json", "Luban-LICENSE.txt"}
            assert archive.testzip() is None
            archive.extractall(dest)
        lesson = work / "课程 样例.lesson.host.json"
        subprocess.run([sys.executable, "-B", ROOT / "tools/import-teacher-lesson.py",
                        ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json", "--out", lesson], check=True)
        player, admin = ports()
        env = {**os.environ, "NOVA_PLAYER_PORT": str(player), "NOVA_ADMIN_PORT": str(admin)}
        env.pop("NOVA_ADMIN_TOKEN", None)
        if os.name == "nt":
            launcher = os.environ.get("COMSPEC", "cmd.exe")
            env["PATH"] = str(Path(dotnet).resolve().parent) + os.pathsep + env["PATH"] if Path(dotnet).is_file() else env["PATH"]
            command = [launcher, "/d", "/v:off", "/c", "Start-Nova.cmd", str(lesson)]
            launch_dir = dest
            help_run = subprocess.run(command[:-1], cwd=launch_dir, env=env, capture_output=True, timeout=8)
            assert help_run.returncode == 64 and b"Usage: Start-Nova.cmd" in help_run.stdout
        else:
            command = [dotnet, str(dest / "Nova.Host.dll"), "--teacher", str(lesson)]
            launch_dir = work
        listing_command = [*command[:-1], "--list-network"] if os.name == "nt" else [
            dotnet, str(dest / "Nova.Host.dll"), "--list-network"]
        listing = subprocess.run(listing_command, cwd=launch_dir, env=env, capture_output=True,
                                 encoding="utf-8", timeout=8)
        if os.name != "nt" and listing.returncode == 69:
            # Restricted Linux runners may block interface enumeration; the Windows job must succeed.
            assert "无法读取本机网卡" in listing.stderr
            print("PASS network-list fallback on restricted Linux runner")
        else:
            assert listing.returncode == 0, listing
            assert "127.0.0.1  仅本机试跑" in listing.stdout and "房间码" not in listing.stdout
            for ip in re.findall(r"^  ([0-9.]+)  ", listing.stdout, flags=re.M):
                assert IPv4Address(ip).is_private
            print("PASS local adapter listing from unpacked teacher bundle")
        for port in (player, admin):
            with socket.socket() as probe:
                probe.bind(("127.0.0.1", port))  # Network listing must never open a game or admin listener.
        refused = subprocess.run([*command, "0.0.0.0"], cwd=launch_dir, env=env, capture_output=True, timeout=8)
        assert refused.returncode == 64, refused
        proc = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True, encoding="utf-8", cwd=launch_dir, env=env)
        rows = Queue()
        Thread(target=lambda: [rows.put(line.rstrip()) for line in iter(proc.stdout.readline, "")], daemon=True).start()

        def until(fragment):
            for _ in range(40):
                row = rows.get(timeout=8)
                if fragment in row:
                    return row
            raise AssertionError(f"Missing console line: {fragment}")

        def say(command, expected):
            proc.stdin.write(command + "\n")
            proc.stdin.flush()
            return until(expected)

        try:
            greeting = until("房间码")
            code = re.search(r"房间码 ([0-9A-F]{12})", greeting)[1]
            assert f"127.0.0.1:{player}" in greeting
            http(player, "/admin/room", expected=404)
            http(admin, "/admin/room", expected=401)
            say("open 20", "所有座位都已就绪")
            seats = [http(player, "/v1/join", method="POST", body={"code": code}) for _ in range(2)]
            for seat in seats:
                http(player, "/v1/ready", method="PUT", token=seat["credential"], body={"ready": True})
            assert "就绪 2" in say("status", "座位 2")
            stale = http(player, "/v1/join", method="POST", body={"code": code})
            say("open 30", "所有座位都已就绪")
            say("status", f'{stale["seatId"]}（未就绪）')
            http(player, "/v1/seat", method="DELETE", expected=401)
            with connect(f"ws://127.0.0.1:{player}/v1/events", subprotocols=["nova.v1"],
                         additional_headers={"Authorization": "Bearer " + stale["credential"]},
                         open_timeout=3, close_timeout=2) as stale_ws:
                assert stale_ws.recv(timeout=2)
                say("remove " + stale["seatId"], "已移除候场座位")
                try:
                    stale_ws.recv(timeout=2)
                    raise AssertionError("Revoked lobby seat still receives snapshots")
                except ConnectionClosed:
                    pass
            http(player, "/v1/snapshot", token=stale["credential"], expected=401)
            say("remove " + stale["seatId"], "找不到")
            replacement = http(player, "/v1/join", method="POST", body={"code": code})
            assert replacement["seatId"] != stale["seatId"]
            http(player, "/v1/seat", method="DELETE", token=replacement["credential"])
            http(player, "/v1/snapshot", token=replacement["credential"], expected=401)
            third = http(player, "/v1/join", method="POST", body={"code": code})
            http(player, "/v1/ready", method="PUT", token=third["credential"], body={"ready": True})
            say("open 3", "时长必须")
            say("open 30", "答题中")
            say("remove " + seats[0]["seatId"], "不能再移除")
            http(player, "/v1/seat", method="DELETE", token=seats[0]["credential"], expected=409)
            say("next 30", "尚未揭晓")
            for seat, answer in zip(seats, ("对", "错")):
                token = seat["credential"]
                frame = http(player, "/v1/snapshot", token=token)
                assert frame["score"] is None and frame["phase"] == "question-open"
                choice = next(choice["id"] for choice in frame["question"]["choices"] if choice["text"] == answer)
                assert http(player, "/v1/submit", method="POST", token=token, body={
                    "roundId": frame["roundId"], "requestId": "test", "choiceIds": [choice]})["receipt"] == "Accepted"
            say("reveal", "已揭晓")
            until("本题统计 | 答对 1 | 答错 1 | 未答 1")
            assert [http(player, "/v1/snapshot", token=s["credential"])["score"] for s in seats] == [10, 0]
            assert "第 2/4 题" in say("next 30", "答题中")
            for number in range(2, 5):
                if number > 2:
                    assert f"第 {number}/4 题" in say("next 30", "答题中")
                say("reveal", "已揭晓")
                until("本题统计 | 答对 0 | 答错 0 | 未答 3")
            say("next 30", "已结算")
            until(f'本场成绩：{seats[0]["seatId"]} 10 分 · {seats[1]["seatId"]} 0 分 · {third["seatId"]} 0 分')
            with connect(f"ws://127.0.0.1:{player}/v1/events", subprotocols=["nova.v1"],
                         additional_headers={"Authorization": "Bearer " + seats[0]["credential"]},
                         open_timeout=3, close_timeout=2) as ws:
                assert ws.recv(timeout=2)
                say("quit", "课堂已关闭")
                assert proc.wait(timeout=8) == 0
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait(timeout=3)
        print("PASS extracted teacher bundle: lobby cleanup, active-seat preservation, operator controls, score isolation and bounded shutdown")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", type=Path, help="Keep the exact tested ZIP at this path.")
    check(parser.parse_args().bundle)
