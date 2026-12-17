import json, math, sys, time, urllib.request
B = "http://127.0.0.1:7777"
def get(p):
    try: return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
    except urllib.error.HTTPError as e: return json.loads(e.read())
x, z, turn = float(sys.argv[1]), float(sys.argv[2]), float(sys.argv[3])
shape = int(sys.argv[4]) if len(sys.argv) > 4 else 0
r = 0.8
get(f"/tool?type=TowerRound&x={x}&z={z}")
print(get(f"/toolbox?label=radio&value={shape}").get("error", "shape set")); get("/toolbox?label=transform_scale&value=1")
steps = max(2, int(abs(turn) / 10))
pts = [(x, z)] + [(x + r * math.cos(math.radians(turn * k / steps)), z + r * math.sin(math.radians(turn * k / steps))) for k in range(steps + 1)]
get("/record?action=start")
s = get("/stroke?pts=" + ";".join(f"{a:.3f},{b:.3f}" for a, b in pts) + "&hover=0.4&hold=0.3&speed=1.2&endhold=0.4")
print(s); time.sleep(s["pending"] + 1)
log = get("/record?action=stop")["log"].splitlines()
rots = [l.split("bucketRot=")[1].split()[0] for l in log if "TowerRound.OnActive" in l and "act=Performing" in l and "bucketRot=" in l]
print("bucket angle while held:", rots[0], "->", rots[-1], " samples:", rots[::8])
