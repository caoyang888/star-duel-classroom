"""Run teacher advertiser and C# passive receiver with real loopback UDP only."""
from pathlib import Path
import os
import socket
import subprocess
import sys
import tempfile

from check_host import ROOT, ports


def check():
    dotnet = os.getenv("DOTNET", "dotnet")
    player, admin = ports()
    env = {**os.environ, "NOVA_PLAYER_PORT": str(player), "NOVA_ADMIN_PORT": str(admin)}
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "test.lesson.host.json"
        subprocess.run([sys.executable, "-B", ROOT / "tools/import-teacher-lesson.py",
                        ROOT / "checks/fixtures/lessons/synthetic-teacher-export.json", "--out", path], check=True)
        host = subprocess.Popen([dotnet, "host/Nova.Host/bin/Release/net10.0/Nova.Host.dll",
                                 "--teacher", path, "--discover"], cwd=ROOT, env=env,
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        try:
            subprocess.run([dotnet, "checks/Nova.Television.Checks/bin/Release/net10.0/Nova.Television.Checks.dll",
                            "discover", str(player)], cwd=ROOT, check=True, timeout=10)
            stdout, _ = host.communicate(input="quit\n", timeout=8)
            assert host.returncode == 0 and "课堂已关闭" in stdout
            # Once the host closed, its periodic new notices must also stop.
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receive:
                receive.bind(("127.0.0.1", 48112))
                receive.settimeout(1.3)
                try:
                    receive.recvfrom(100)
                    raise AssertionError("Received a notice after teacher host exited.")
                except TimeoutError:
                    pass
        finally:
            if host.poll() is None:
                host.kill()
                host.wait()


if __name__ == "__main__":
    check()
