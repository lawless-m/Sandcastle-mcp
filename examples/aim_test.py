import json, sys, time, urllib.request
B = "http://127.0.0.1:7777"
def get(p):
    try: return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
    except urllib.error.HTTPError as e: return json.loads(e.read())
get("/tool?type=TowerRound&x=-5.5&z=6")
print(get("/toolbox?label=radio&value=1").get("error", "shape 1 set"))
for x, ang in ((-5.5, 0), (-4.0, 90), (-2.5, 200)):
    get("/record?action=start")
    r = get(f"/tower?x={x}&z=6&angle={ang}")
    if "error" in r: print(r); continue
    t0 = time.time()
    time.sleep(1.0)
    while get("/controls")["driving"] and time.time() - t0 < 12: time.sleep(0.2)
    log = get("/record?action=stop")["log"].splitlines()
    rel = [l for l in log if "TowerRound.OnAction phase=Cancelled" in l]
    start = [l for l in log if "TowerRound.OnAction phase=Started" in l]
    a0 = start[0].split("bucketRot=")[1].split()[0] if start else "?"
    a1 = rel[0].split("bucketRot=")[1].split()[0] if rel else "?"
    dur = rel[0].split("dur=")[1].split()[0] if rel else "?"
    print(f"target {ang:3}: bucket {a0} at press -> {a1} at release, held {dur} s, took {time.time()-t0:.1f} s")
