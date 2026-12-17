import json, time, urllib.request
B = "http://127.0.0.1:7777"
def get(p):
    try: return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
    except urllib.error.HTTPError as e: return json.loads(e.read())
cx, cz, d = -3.5, -1.0, 1.0
corners = [(cx - d, cz - d), (cx + d, cz - d), (cx + d, cz + d), (cx - d, cz + d)]
print(get(f"/tool?type=TowerRound&x={corners[0][0]}&z={corners[0][1]}"))
get("/toolbox?label=radio&value=0"); print([(c["label"], c["value"]) for c in get("/toolbox?label=transform_scale&value=0.8")["controls"]])
for x, z in corners:
    r = get(f"/stroke?pts={x},{z}&hover=0.4&hold=1.3&endhold=0")
    print((x, z), r)
    if "pending" in r: time.sleep(r["pending"] + 0.8)
