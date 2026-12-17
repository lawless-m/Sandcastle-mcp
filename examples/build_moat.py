import json, math, time, urllib.request
B = "http://127.0.0.1:7777"
def get(p): return json.loads(urllib.request.urlopen(B + p, timeout=10).read())
cx, cz, R, drop = -3.5, -1.0, 2.4, 0.9
get(f"/tool?type=ShovelMedium&x={cx - R}&z={cz}")
done = 0
for lap in range(2):
    for k in range(24):
        a = math.radians(k * 15 + lap * 7.5)
        sx, sz = cx + R * math.cos(a), cz + R * math.sin(a)
        b = a + math.radians(40)            # throw inwards, a little round the ring, to spread the mound
        dx, dz = cx + drop * math.cos(b), cz + drop * math.sin(b)
        r = get(f"/stroke?pts={sx:.2f},{sz:.2f};{dx:.2f},{dz:.2f}&hover=0.3&hold=0.05&speed=8&endhold=0.3")
        time.sleep(r["pending"] + 0.15)
        done += 1
print("scoops:", done)
