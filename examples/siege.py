import json, urllib.request, time
B = "http://127.0.0.1:7777"
def get(p): return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
def flags(): return [i for i in get("/items")["items"] if i["type"] == "Flag"]
def show(fs): return " ".join(f"{f['name'][-3:]}:{f['pos'][1]:.2f}" for f in fs)
start = {f["name"]: f["pos"][1] for f in flags()}
for w in range(1, 13):
    get("/wave?hold=6"); time.sleep(24)
    fs = flags()
    standing = [f for f in fs if f["pos"][1] > 1.6]
    print(f"wave {w}: {show(fs)}  standing above the beach: {len(standing)}", flush=True)
    if not standing: break
