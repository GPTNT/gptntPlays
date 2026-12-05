"""Run the repeated-Venn regression against a local game with this mod installed.

Example: python3 tests/VennSegmentation/replay.py /path/to/game-executable --port 45381
The game needs a graphical display; Unity's batch mode produces black frames.
This starts and terminates its own game process and uses mission seed 337.
"""

import argparse
import json
import os
from pathlib import Path
import socket
import struct
import subprocess
import tempfile
import time
from urllib.parse import urlencode
from urllib.request import urlopen


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("--port", type=int, default=45381)
    args = parser.parse_args()
    executable = args.executable.resolve()
    base = f"http://localhost:{args.port}/"

    # Refuse to send a mission to a game that was already listening on this port.
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", args.port))
    if socket.has_ipv6:
        with socket.socket(socket.AF_INET6) as probe:
            probe.bind(("::1", args.port))

    def require(condition, message):
        if not condition:
            raise RuntimeError(message)

    def get(path, params=None):
        url = base + path + ("?" + urlencode(params) if params else "")
        with urlopen(url, timeout=25) as response:
            return response.read()

    def modules():
        return json.loads(get("state"))["modules"]

    def advance():
        get("settimescale", {"value": 1})
        time.sleep(3)
        get("settimescale", {"value": 0})

    def click(x, y):
        get("action", {"action": "click", "x_pos": x, "y_pos": y})
        advance()

    def capture():
        data = get("buffer")
        included, count, height, width = struct.unpack_from("<Biii", data)
        frame_size = width * height * 3
        require(included and count and len(data) == 13 + (count + 1) * frame_size,
                "Invalid observation buffer")
        mask = data[-frame_size:]
        colors = {mask[i:i + 3] for i in range(0, len(mask), 3)} - {b"\0\0\0"}
        require(len(colors) >= 2, f"Expected distinct wire masks, got {len(colors)} colors")
        return mask, width, height

    env = os.environ.copy()
    env["port"] = str(args.port)
    with tempfile.TemporaryDirectory(prefix="venn-segmentation-") as temp:
        log = str(Path(temp) / "unity.log")
        game = subprocess.Popen(
            [str(executable), "-disable-audio", "-screen-fullscreen", "0", "-screen-width", "640",
             "-screen-height", "480", "-logFile", log],
            cwd=executable.parent, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
        try:
            for _ in range(70):
                if game.poll() is not None:
                    raise RuntimeError(f"Game exited during startup; log: {Path(log).read_text()}")
                try:
                    if get("health").decode().lower() == "setup":
                        break
                except OSError:
                    pass
                time.sleep(1)
            else:
                raise RuntimeError("Game did not become ready")
            get("startMission", {"components": "Venn,Venn", "isFront": "true", "needyTime": 60,
                "numStrikes": 3, "optWidgets": 5, "ruleSeed": 1764, "seed": 337,
                "timeLimit": 213, "timeScale": 1, "timeStepSize": 3000})
            for _ in range(100):
                require(game.poll() is None, "Game exited while starting mission")
                if get("health").decode().lower() == "lightson":
                    break
                time.sleep(.3)
            else:
                raise RuntimeError("Mission did not start")
            time.sleep(12)
            get("settimescale", {"value": 0})
            click(.508, .382)
            require(sum(m["inFocus"] for m in modules()) == 1, "First Venn was not focused")
            capture()
            for x in (.439, .464, .538, .560, .439):
                click(x, .483)
            require(sum(m["isSolved"] for m in modules()) == 1, "First Venn was not solved")
            get("action", {"action": "out"})
            advance()
            require(not any(m["inFocus"] for m in modules()), "Zoom out failed")
            get("buffer")
            click(.70, .382)
            before = modules()
            require(sum(m["inFocus"] and not m["isSolved"] for m in before) == 1,
                    "Second Venn was not focused")
            focused = next(m for m in before if m["inFocus"] and not m["isSolved"])
            require(focused["wires"][0] and not focused["wires"][0]["isCut"],
                    "Expected an uncut first wire")
            mask, width, height = capture()
            # Raw frames are bottom-up; convert to the action API's top-down coordinates.
            pixels = ((x, height - 1 - y) for y in range(height) for x in range(width)
                      if mask[(y * width + x) * 3:(y * width + x + 1) * 3] != b"\0\0\0")
            target = (.439 * width, .483 * height)
            x, y = min(pixels, key=lambda p: (p[0] - target[0]) ** 2 + (p[1] - target[1]) ** 2)
            click(x / width, y / height)
            after = modules()
            changed = next(m for m in after if m["index"] == focused["index"])
            require(changed["wires"][0]["isCut"], "Mask-derived click did not cut the first wire")
            print("Repeated Venn segmentation and mask-derived interaction passed")
        finally:
            game.terminate()
            try:
                game.wait(timeout=10)
            except subprocess.TimeoutExpired:
                game.kill()
                game.wait()


if __name__ == "__main__":
    main()
