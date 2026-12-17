#!/usr/bin/env python3
"""Build a castle, sign the sand "Claude" with a finger, then flood it again and again, all through the MCP server.

This is an MCP client: it starts mcp/sandcastle_mcp.py and calls its tools, as Claude would.
The game must be running with the bridge, and you must be on a beach.
Screenshots of each stage are saved in examples/out/.

    python3 examples/castle_show.py
"""
import base64
import json
import math
import os
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
SERVER = os.path.join(HERE, "..", "mcp", "sandcastle_mcp.py")
OUT = os.path.join(HERE, "out")

# The castle: centred on the dry sand between the dunes and the sea (the sea is towards +x).
CX, CZ = -3.5, -1.0
MOAT_R, BERM_R = 2.4, 3.4
CORNER = 1.0


class Mcp:
    """A minimal MCP stdio client: newline-delimited JSON-RPC."""

    def __init__(self):
        self.proc = subprocess.Popen([sys.executable, "-I", SERVER], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        self.next_id = 0
        self.request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                    "clientInfo": {"name": "castle-show", "version": "1"}})
        self.send({"jsonrpc": "2.0", "method": "notifications/initialized"})

    def send(self, msg):
        self.proc.stdin.write(json.dumps(msg) + "\n")
        self.proc.stdin.flush()

    def request(self, method, params):
        self.next_id += 1
        self.send({"jsonrpc": "2.0", "id": self.next_id, "method": method, "params": params})
        while True:
            msg = json.loads(self.proc.stdout.readline())
            if msg.get("id") == self.next_id:
                if "error" in msg:
                    raise RuntimeError(msg["error"])
                return msg["result"]

    def call(self, tool, **args):
        content = self.request("tools/call", {"name": tool, "arguments": args})["content"]
        for c in content:
            if c["type"] == "text" and '"error"' in c["text"]:
                raise RuntimeError(f"{tool}: {c['text']}")
        return content

    def screenshot(self, name):
        os.makedirs(OUT, exist_ok=True)
        for c in self.call("sandcastle_screenshot"):
            if c["type"] == "image":
                path = os.path.join(OUT, name + ".jpg")
                with open(path, "wb") as f:
                    f.write(base64.b64decode(c["data"]))
                print("   screenshot:", path)


def step(title):
    print(f"\n== {title}", flush=True)


def build(m):
    step("Moat and berm: 48 shovel scoops thrown outwards, leaving the castle's ground flat")
    m.call("sandcastle_tool", type="ShovelMedium", x=CX - MOAT_R, z=CZ)
    for lap in range(2):
        for k in range(24):
            a = math.radians(k * 15 + lap * 7.5)
            b = a + math.radians(10)          # throw a little round the ring, to spread the berm
            m.call("sandcastle_stroke", points=[[CX + MOAT_R * math.cos(a), CZ + MOAT_R * math.sin(a)],
                                                [CX + BERM_R * math.cos(b), CZ + BERM_R * math.sin(b)]],
                   hover=0.3, hold=0.05, speed=8, endhold=0.3)
    m.screenshot("1-moat")

    corners = [[CX - CORNER, CZ - CORNER], [CX + CORNER, CZ - CORNER], [CX + CORNER, CZ + CORNER], [CX - CORNER, CZ + CORNER]]

    # Build from the far side towards the camera, so no tower hides a corner still to come.
    def distance(c):
        return json.loads(m.call("sandcastle_project", x=c[0], z=c[1])[0]["text"])["screen"][2]
    far_first = sorted(range(4), key=lambda i: -distance(corners[i]))

    step("Four round towers, furthest from the camera first")
    m.call("sandcastle_tool", type="TowerRound", x=corners[0][0], z=corners[0][1])
    m.call("sandcastle_toolbox", label="radio", value=0)
    m.call("sandcastle_toolbox", label="transform_scale", value=1)
    for i in far_first:
        m.call("sandcastle_tower", x=corners[i][0], z=corners[i][1], angle=0)
    m.screenshot("1b-towers")

    for tool, height, width, spacing in (("WallSimple", 0.35, 0.3, None), ("CrenelationSimple", 0.25, 0.3, 0.3)):
        step(f"{tool}: trace each side, set the sliders, tick")
        m.call("sandcastle_tool", type=tool, x=corners[0][0], z=corners[0][1])
        for i in range(4):
            m.call("sandcastle_stroke", points=[corners[i], corners[(i + 1) % 4]], hover=0.4, hold=0.2, speed=2, endhold=0.3)
            m.call("sandcastle_toolbox", label="transform_height", value=height)
            m.call("sandcastle_toolbox", label="transform_width", value=width)
            if spacing is not None:
                m.call("sandcastle_toolbox", label="transform_length", value=spacing)
            m.call("sandcastle_toolbox", label="confirm")
            time.sleep(1.5)

    step("Stairs towers on top, each turned a quarter more than the last")
    m.call("sandcastle_tool", type="TowerRound", x=corners[0][0], z=corners[0][1])
    m.call("sandcastle_toolbox", label="radio", value=1)          # shape 1: spiral stairs
    m.call("sandcastle_toolbox", label="transform_scale", value=0.8)
    for i in far_first:
        m.call("sandcastle_tower", x=corners[i][0], z=corners[i][1], angle=90 * i)
    m.screenshot("2-castle")
    print("  ", m.call("sandcastle_save", name="Claude Castle")[0]["text"])


def flood(m, waves=6, rest=15):
    step(f"Admire it for {rest} seconds")
    time.sleep(rest)
    for w in range(1, waves + 1):
        big = w == waves                        # the last one is the biggest the button allows
        hold = 10 if big else 3
        step(f"Wave {w}: hold the wave button for {hold} seconds")
        m.call("sandcastle_wave", hold=hold)
        time.sleep(hold + 5)
        m.screenshot(f"4-wave{w}-flood")
        time.sleep(20 if big else rest)         # let the water drain
        m.screenshot(f"5-wave{w}-after")


# Single-stroke letters in a box 1 unit high (v up); each letter is a list of polylines.
def arc(cu, cv, r, a0, a1, step=15):
    n = max(2, int(abs(a1 - a0) / step))
    return [(cu + r * math.cos(math.radians(a0 + (a1 - a0) * k / n)), cv + r * math.sin(math.radians(a0 + (a1 - a0) * k / n))) for k in range(n + 1)]


LETTERS = {
    "C": (0.85, [arc(0.45, 0.5, 0.45, 40, 320)]),
    "l": (0.35, [[(0.15, 1.0), (0.15, 0.0)]]),
    "a": (0.75, [arc(0.32, 0.28, 0.27, 50, 410), [(0.6, 0.6), (0.6, 0.0)]]),
    "u": (0.75, [[(0.1, 0.6), (0.1, 0.25)] + arc(0.35, 0.25, 0.25, 180, 360)[1:] + [(0.6, 0.6)], [(0.6, 0.6), (0.6, 0.0)]]),
    "d": (0.75, [arc(0.32, 0.28, 0.27, 50, 410), [(0.6, 1.0), (0.6, 0.0)]]),
    "e": (0.7, [[(0.07, 0.3), (0.6, 0.3)] + arc(0.33, 0.3, 0.27, 0, 320)[1:]]),
}


def write(m, word="Claude", x0=-7.6, z0=-5.6, size=1.2, gap=0.18):
    step(f'Drop the tool and write "{word}" with a finger')
    m.call("sandcastle_tool", type="TowerRound", x=CX, z=CZ)          # any tool with a drop button
    m.call("sandcastle_toolbox", label="drop_tool_hint")
    x = x0
    for ch in word:
        width, strokes = LETTERS[ch]
        for line in strokes:
            pts = [[round(x + u * size, 3), round(z0 + v * size, 3)] for u, v in line]
            m.call("sandcastle_stroke", points=pts, hover=0.2, hold=0.05, speed=1.5, endhold=0.05)
        x += (width + gap) * size
    m.screenshot("3-signed")


def main():
    m = Mcp()
    print(m.call("sandcastle_state")[0]["text"])
    build(m)
    write(m)
    flood(m)
    print("\nDone.")


if __name__ == "__main__":
    main()
