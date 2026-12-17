import json, sys, time, urllib.request
B = "http://127.0.0.1:7777"
def get(p):
    try: return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
    except urllib.error.HTTPError as e: return json.loads(e.read())
tool, height, width = sys.argv[1], float(sys.argv[2]), float(sys.argv[3])
spacing = sys.argv[4] if len(sys.argv) > 4 else None
cx, cz, d = -3.5, -1.0, 1.0
c = [(cx - d, cz - d), (cx + d, cz - d), (cx + d, cz + d), (cx - d, cz + d)]
print(get(f"/tool?type={tool}&x={c[0][0]}&z={c[0][1]}"))
for i in range(4):
    (ax, az), (bx, bz) = c[i], c[(i + 1) % 4]
    r = get(f"/stroke?pts={ax},{az};{bx},{bz}&hover=0.4&hold=0.2&speed=2&endhold=0.3")
    time.sleep(r["pending"] + 0.5)
    panel = get("/toolbox")["controls"]
    print(i, [(p["label"], p["min"], p["max"]) for p in panel])
    get(f"/toolbox?label=transform_height&value={height}")
    get(f"/toolbox?label=transform_width&value={width}")
    if spacing: get(f"/toolbox?label=transform_length&value={spacing}")
    print("  confirm:", get("/toolbox?label=confirm"))
    time.sleep(1.5)
