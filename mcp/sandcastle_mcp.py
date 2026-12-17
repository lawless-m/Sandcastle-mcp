#!/usr/bin/env python3
"""MCP server (stdio, no dependencies) exposing the Sandcastle Bridge plugin as tools.

The plugin serves HTTP on 127.0.0.1:7777 inside the game. Screenshots are taken
from the X11 desktop by grabbing the game window.
"""
import base64
import json
import subprocess
import time
import sys
import urllib.parse
import urllib.request

BRIDGE = "http://127.0.0.1:7777"
SHADES = " .:-=+*#%@"

TOOLS = [
    {
        "name": "sandcastle_state",
        "description": "Game phase, pause state, play time and the beach's world-space bounds (min/max x,y,z).",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "sandcastle_heightmap",
        "description": "Sample the beach on an n x n grid. Returns an ASCII shaded map of sand height "
                       "(row 0 = min z, column 0 = min x), a water map ('~' where water is deep), "
                       "the height range, and the raw grid if raw=true.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "n": {"type": "integer", "description": "Grid size, 2-128. Default 32."},
                "raw": {"type": "boolean", "description": "Also return the raw height and water arrays."},
            },
        },
    },
    {
        "name": "sandcastle_paint",
        "description": "Apply the game's own ground brush (Ground.Paint). op: Add, Sub, Blend, Stamp, Smooth, Fill, "
                       "Push, Min, Max, Smear, StampMax. x,z position and sx,sy,sz scale are world units; yaw in degrees. "
                       "shape: Circle, Box, Diamond. easing: Linear, Constant, OutQuad, etc. "
                       "sand/sediment/obstacle/fertility are the brush's cell values; their exact effect is being "
                       "worked out by experiment, so check the heightmap afterwards.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "op": {"type": "string"}, "x": {"type": "number"}, "y": {"type": "number"}, "z": {"type": "number"},
                "sx": {"type": "number"}, "sy": {"type": "number"}, "sz": {"type": "number"},
                "yaw": {"type": "number"}, "shape": {"type": "string"}, "easing": {"type": "string"},
                "sand": {"type": "number"}, "sediment": {"type": "number"},
                "obstacle": {"type": "number"}, "fertility": {"type": "number"},
            },
            "required": ["op", "x", "z"],
        },
    },
    {
        "name": "sandcastle_console",
        "description": "Run one command in the game's own developer console and return the console text. "
                       "'help' lists commands. Full game includes: stamp [Image path] (prints an image in the sand; "
                       "use a Windows path such as Z:\\path\\to\\stamps\\castle.png), waterlvl [Height], "
                       "spawn [Item Type], evap, sun [deg], timelapse [speed], sim.",
        "inputSchema": {"type": "object", "properties": {"cmd": {"type": "string"}}, "required": ["cmd"]},
    },
    {
        "name": "sandcastle_tool",
        "description": "Take a tool into hand the way the toolbar does (fair play). type is an Item type such as "
                       "ShovelMedium, RakeMedium, TowerRound, WallSimple, CrenelationSimple. If the tool is not on the "
                       "beach yet it is placed at x,z first.",
        "inputSchema": {"type": "object", "properties": {"type": {"type": "string"}, "x": {"type": "number"}, "z": {"type": "number"}},
                        "required": ["type"]},
    },
    {
        "name": "sandcastle_stroke",
        "description": "Use the held tool with the player's controls: hover at the first point, press and hold for "
                       "`hold` seconds, glide along the points at `speed` units/s, release. The shovel scoops while "
                       "held still (longer hold = more sand), carries while moving, and drops where released. "
                       "points is a list of [x, z] beach positions. Waits until the stroke has finished.",
        "inputSchema": {"type": "object", "properties": {
            "points": {"type": "array", "items": {"type": "array", "items": {"type": "number"}}},
            "hold": {"type": "number", "description": "Seconds held at the first point. Default 0.15."},
            "speed": {"type": "number", "description": "Glide speed in beach units per second. Default 8 (a brisk hand)."},
            "hover": {"type": "number", "description": "Seconds to aim before pressing. Default 0.5."},
            "endhold": {"type": "number", "description": "Seconds resting at the last point before release, while the blade catches up with the pointer. Default 0.3."},
        }, "required": ["points"]},
    },
    {
        "name": "sandcastle_toolbox",
        "description": "The held tool's options panel, worked as the player's clicks would. With no label it lists the "
                       "controls (sliders with min/max, radio options, buttons). With label it sets a slider "
                       "(e.g. transform_scale, vegetation, transform_width, transform_height, transform_length), picks "
                       "a radio option by its value (tower shape: -1 random, 0..4), or presses a button "
                       "(confirm = tick, cancel = cross). Walls and crenellations: stroke the line first, then set "
                       "the sliders and press confirm.",
        "inputSchema": {"type": "object", "properties": {"label": {"type": "string"}, "value": {"type": "number"}}},
    },
    {
        "name": "sandcastle_tower",
        "description": "Place the held tower (TowerRound) at x,z turned to a bucket angle in degrees, the way a player "
                       "does: press, step out to the rim, creep round while watching the bucket, release when it reads "
                       "the angle. The bucket otherwise keeps whatever angle it drifted to while carried. Pick the shape "
                       "with sandcastle_toolbox first (shape 1 = spiral stairs). Waits until the tower is placed. "
                       "Before pressing it checks the spot is in view: if the pointer's line from the camera meets a "
                       "tower or a bank first, it presses nothing and returns an error. Build the corners furthest "
                       "from the camera first (see sandcastle_project).",
        "inputSchema": {"type": "object", "properties": {"x": {"type": "number"}, "z": {"type": "number"},
                        "angle": {"type": "number"}}, "required": ["x", "z", "angle"]},
    },
    {
        "name": "sandcastle_hover",
        "description": "Move the pointer to beach point x,z without pressing, carrying whatever is held, as a player "
                       "moves the mouse. The hand then rests there for 2 seconds: press the panel's drop_tool_hint "
                       "button with sandcastle_toolbox in that time to put the held tool down there.",
        "inputSchema": {"type": "object", "properties": {"x": {"type": "number"}, "z": {"type": "number"},
                        "seconds": {"type": "number", "description": "how long the move takes (default 0.6)"}},
                        "required": ["x", "z"]},
    },
    {
        "name": "sandcastle_camera",
        "description": "Cut the camera to a shot, or with no arguments report the current one. x,z: the beach point "
                       "to look at (the castle stands near -3.5,-1; the sea is towards +x). heading: the way the "
                       "camera faces, 0 = along the shore towards +z, 90 = out to sea, 180 = along the shore towards "
                       "-z, 270 = inland. tilt: degrees below the horizon, 5..90 (90 = straight down). zoom: 0 far "
                       "(about 90 m) .. 1 close. Arguments left out keep their current value.",
        "inputSchema": {"type": "object", "properties": {"x": {"type": "number"}, "z": {"type": "number"},
                        "y": {"type": "number", "description": "height of the point looked at; the sand is about 1.2"},
                        "heading": {"type": "number"}, "tilt": {"type": "number"}, "zoom": {"type": "number"}}},
    },
    {
        "name": "sandcastle_project",
        "description": "Where the beach point x,z is on the screen, in pixels from the bottom left, and its distance "
                       "from the camera. Use it to check a point is in view, or to work from the far side towards "
                       "the camera.",
        "inputSchema": {"type": "object", "properties": {"x": {"type": "number"}, "z": {"type": "number"}},
                        "required": ["x", "z"]},
    },
    {
        "name": "sandcastle_save",
        "description": "Save the beach as the game's save does, as <name>.save next to the player's saves.",
        "inputSchema": {"type": "object", "properties": {"name": {"type": "string"}}},
    },
    {
        "name": "sandcastle_wave",
        "description": "The wave button: press, hold for `hold` seconds (longer builds a bigger wave), release to send it.",
        "inputSchema": {"type": "object", "properties": {"hold": {"type": "number"}}},
    },
    {
        "name": "sandcastle_screenshot",
        "description": "Screenshot of the game window as the player sees it.",
        "inputSchema": {"type": "object", "properties": {"width": {"type": "integer", "description": "Resize to this width. Default 1280."}}},
    },
]


def bridge(path, params=None):
    url = BRIDGE + path
    if params:
        url += "?" + urllib.parse.urlencode({k: v for k, v in params.items() if v is not None}, quote_via=urllib.parse.quote)
    try:
        with urllib.request.urlopen(url, timeout=10) as r:
            return json.loads(r.read())
    except urllib.error.HTTPError as e:
        return json.loads(e.read())


def ascii_map(values, n, lo, hi, charset):
    span = (hi - lo) or 1.0
    rows = []
    for j in range(n):
        row = values[j * n:(j + 1) * n]
        rows.append("".join(charset[min(len(charset) - 1, int((v - lo) / span * (len(charset) - 1) + 0.5))] for v in row))
    return "\n".join(rows)


def heightmap(args):
    d = bridge("/heightmap", {"n": args.get("n", 32)})
    if "error" in d:
        return [text(json.dumps(d))]
    n, g, w = d["n"], d["ground"], d["water"]
    lo, hi = min(g), max(g)
    water = "\n".join("".join("~" if w[j * n + i] > 0.05 else "." for i in range(n)) for j in range(n))
    out = (f"grid {n}x{n}, bounds min {d['boundsMin']} max {d['boundsMax']}\n"
           f"sand height {lo:.3f} .. {hi:.3f}  (shades '{SHADES}' low->high)\n\n"
           f"{ascii_map(g, n, lo, hi, SHADES)}\n\nwater (~ = more than 0.05):\n{water}")
    if args.get("raw"):
        out += "\n\nraw: " + json.dumps({"ground": g, "water": w})
    return [text(out)]


def screenshot(args):
    win = subprocess.run(["xdotool", "search", "--name", "^Sandcastle$"], capture_output=True, text=True).stdout.split()
    if not win:
        return [text("game window not found")]
    png = subprocess.run(["import", "-window", win[-1], "png:-"], capture_output=True).stdout
    jpg = subprocess.run(["magick", "png:-", "-resize", f"{args.get('width', 1280)}x", "-quality", "85", "jpg:-"],
                         input=png, capture_output=True).stdout
    return [{"type": "image", "data": base64.b64encode(jpg).decode(), "mimeType": "image/jpeg"}]


def stroke(args):
    pts = ";".join(f"{x},{z}" for x, z in args["points"])
    params = {"pts": pts, "hold": args.get("hold", 0.15), "speed": args.get("speed", 8),
              "hover": args.get("hover", 0.5), "endhold": args.get("endhold", 0.3)}
    r = bridge("/stroke", params)
    if "error" in r:
        return [text(json.dumps(r))]
    # Wait until the hand has finished (it then rests where it stopped, which is not driving).
    time.sleep(0.1)
    deadline = time.time() + r["pending"] + 3
    while bridge("/controls").get("driving") and time.time() < deadline:
        time.sleep(0.05)
    return [text(f"stroke done ({r['seconds']:.1f} s)")]


def text(s):
    return {"type": "text", "text": s}


def call(name, args):
    if name == "sandcastle_state":
        return [text(json.dumps(bridge("/state")))]
    if name == "sandcastle_heightmap":
        return heightmap(args)
    if name == "sandcastle_paint":
        return [text(json.dumps(bridge("/paint", args)))]
    if name == "sandcastle_console":
        d = bridge("/console", {"cmd": args["cmd"]})
        return [text(d.get("log", json.dumps(d)))]
    if name == "sandcastle_tool":
        return [text(json.dumps(bridge("/tool", args)))]
    if name == "sandcastle_tower":
        r = bridge("/tower", args)
        if "error" in r:
            return [text(json.dumps(r))]
        time.sleep(0.1)
        deadline = time.time() + r["maxSeconds"] + 2
        while bridge("/controls").get("driving") and time.time() < deadline:
            time.sleep(0.05)
        err = bridge("/controls").get("placeError")
        return [text(json.dumps({"error": err}) if err else "tower placed")]
    if name == "sandcastle_hover":
        r = bridge("/hover", args)
        if "error" in r:
            return [text(json.dumps(r))]
        time.sleep(0.1)
        while bridge("/controls").get("driving"):
            time.sleep(0.05)
        return [text("pointer there")]
    if name == "sandcastle_camera":
        params = {k: args[k] for k in ("x", "y", "z", "zoom") if k in args}
        if "tilt" in args:
            params["rx"] = args["tilt"] - 90           # the rig's orbit: 0 looks straight down
        if "heading" in args:
            params["ry"] = args["heading"]
        r = bridge("/camera", params)
        if "orbit" in r:
            rx = r["orbit"][0]
            r = {"x": r["pivot"][0], "y": r["pivot"][1], "z": r["pivot"][2], "heading": round(r["orbit"][1], 1),
                 "tilt": round(90 + (rx - 360 if rx > 180 else rx), 1), "zoom": round(r["zoom"], 3)}
        return [text(json.dumps(r))]
    if name == "sandcastle_project":
        return [text(json.dumps(bridge("/project", args)))]
    if name == "sandcastle_save":
        return [text(json.dumps(bridge("/save", args)))]
    if name == "sandcastle_wave":
        return [text(json.dumps(bridge("/wave", args)))]
    if name == "sandcastle_toolbox":
        return [text(json.dumps(bridge("/toolbox", args)))]
    if name == "sandcastle_stroke":
        return stroke(args)
    if name == "sandcastle_screenshot":
        return screenshot(args)
    raise ValueError(f"unknown tool {name}")


def handle(msg):
    method, mid = msg.get("method"), msg.get("id")
    if method == "initialize":
        result = {"protocolVersion": msg["params"].get("protocolVersion", "2025-06-18"),
                  "capabilities": {"tools": {}},
                  "serverInfo": {"name": "sandcastle", "version": "0.2.0"}}
    elif method == "tools/list":
        result = {"tools": TOOLS}
    elif method == "tools/call":
        p = msg["params"]
        try:
            result = {"content": call(p["name"], p.get("arguments") or {})}
        except Exception as e:  # report bridge failures to the caller rather than dropping the session
            result = {"content": [text(f"{type(e).__name__}: {e}")], "isError": True}
    elif method == "ping":
        result = {}
    else:
        if mid is None:
            return None  # notification
        return {"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": f"no method {method}"}}
    return {"jsonrpc": "2.0", "id": mid, "result": result}


def main():
    for line in sys.stdin:
        if not line.strip():
            continue
        reply = handle(json.loads(line))
        if reply is not None:
            sys.stdout.write(json.dumps(reply) + "\n")
            sys.stdout.flush()


if __name__ == "__main__":
    main()
