"""Draw a 2:1 greyscale stamp of a castle island for Sandcastle's `stamp` console command.

Calibration from the first stamp: white is about 3 units of sand, black is the sea floor,
and the default water level (1 unit) sits near grey 0.33. The image covers the whole
30 x 15 beach, so 1 pixel is 30/1024 units on both axes.
"""
import sys

import numpy as np
from PIL import Image, ImageFilter

W, H = 1024, 512
x = (np.arange(W) + 0.5) / W * 30 - 15          # world x, -15..15
z = (np.arange(H) + 0.5) / H * 15 - 7.5         # world z, -7.5..7.5
X, Z = np.meshgrid(x, z)


def superellipse(cx, cz, rx, rz, p=4):
    """Normalised distance: 1.0 on a rounded-rectangle outline."""
    return (np.abs((X - cx) / rx) ** p + np.abs((Z - cz) / rz) ** p) ** (1 / p)


def disc(cx, cz, r):
    return np.hypot(X - cx, Z - cz) <= r


def box(x0, z0, x1, z1):
    return (X >= x0) & (X <= x1) & (Z >= z0) & (Z <= z1)


def crenellated_ring(cx, cz, r, band, count):
    """Merlons: alternating segments of an outer ring."""
    d = np.hypot(X - cx, Z - cz)
    a = np.arctan2(Z - cz, X - cx)
    return (d <= r) & (d >= r - band) & (np.floor((a + np.pi) / (2 * np.pi) * count * 2) % 2 == 0)


def crenellated_box_edge(x0, z0, x1, z1, band, step):
    inner = box(x0 + band, z0 + band, x1 - band, z1 - band)
    edge = box(x0, z0, x1, z1) & ~inner
    along = np.where(np.abs(X - x0) < band, Z, np.where(np.abs(X - x1) < band, Z, X))
    return edge & (np.floor(along / step) % 2 == 0)


SEA, SHORE, MOAT, MOUND, YARD, WALL, TOWER, MERLON = 0.04, 0.20, 0.18, 0.55, 0.58, 0.80, 0.90, 1.0
h = np.full((H, W), SEA)

# Coast: the sea comes from the right (+x). Dunes on the left slope to a beach, then the shore.
land = 0.55 - 0.15 * np.clip((X + 15) / 20, 0, 1)                 # 0.55 at the left edge to 0.40 at x=5
shore = np.clip((11 - X) / 6, 0, 1)                                 # fades to sea between x=5 and x=11
h = SEA + (land - SEA) * shore ** 1.5
r = np.where(X < 10.5, 0.0, 2.0)                                     # "on land" mask for the harbour and channel
# A sandy spit curling out into the sea, for the lighthouse.
spit = (np.hypot(X - 9.0, Z + 3.6) < 3.6) & (np.hypot(X - 9.0, Z + 3.6) > 2.6) & (X > 9.0) & (Z < -3.0)
h = np.where(spit, np.maximum(h, 0.42), h)

# Castle mound, with the moat cut around it and a channel out to the sea on the east.
cx, cz = -2.0, 0.0
m = superellipse(cx, cz, 5.0, 5.0)
h = np.where((m >= 1.0) & (m < 1.22), MOAT, h)
h = np.where(box(cx + 5.0, -0.7, 12, 0.7), np.minimum(h, MOAT), h)
h = np.where(m < 1.0, MOUND + 0.05 * np.clip((1.0 - m) / 0.15, 0, 1), h)

# Causeway across the moat on the west side, up to the gate.
h = np.where(box(cx - 6.4, -0.8, cx - 4.4, 0.8), 0.50, h)

# Courtyard, curtain wall (with a gate gap on the west), crenellations on top.
h = np.where(box(cx - 4.0, -4.0, cx + 4.0, 4.0), YARD, h)
outer, inner = box(cx - 4.0, -4.0, cx + 4.0, 4.0), box(cx - 3.4, -3.4, cx + 3.4, 3.4)
wall = outer & ~inner & ~box(cx - 4.1, -0.7, cx - 3.3, 0.7)
h = np.where(wall, WALL, h)
h = np.where(wall & crenellated_box_edge(cx - 4.0, -4.0, cx + 4.0, 4.0, 0.25, 0.5), MERLON - 0.08, h)

# Four round corner towers and two gatehouse towers.
for tx, tz, tr in [(cx - 4, -4, 1.1), (cx + 4, -4, 1.1), (cx - 4, 4, 1.1), (cx + 4, 4, 1.1),
                   (cx - 4, -1.3, 0.7), (cx - 4, 1.3, 0.7)]:
    h = np.where(disc(tx, tz, tr), TOWER, h)
    h = np.where(crenellated_ring(tx, tz, tr, 0.25, 8 if tr > 1 else 6), MERLON, h)

# Square keep in the courtyard, crenellated, with a little round turret on top.
kx0, kz0, kx1, kz1 = cx - 1.4, -1.4, cx + 1.4, 1.4
h = np.where(box(kx0, kz0, kx1, kz1), TOWER - 0.02, h)
h = np.where(crenellated_box_edge(kx0, kz0, kx1, kz1, 0.25, 0.45), MERLON, h)
h = np.where(disc(cx + 0.6, 0.6, 0.45), MERLON, h)

# Harbour on the shore: a round basin on the channel, with a pier.
h = np.where(disc(7.5, 1.6, 2.0), np.minimum(h, MOAT - 0.06), h)
h = np.where(box(7.1, 1.2, 7.6, 3.4), 0.42, h)

# Lighthouse at the tip of the spit.
h = np.where(disc(12.4, -4.6, 0.7), TOWER, h)
h = np.where(disc(12.4, -4.6, 0.35), MERLON, h)

img = Image.fromarray((np.clip(h, 0, 1) * 255).astype(np.uint8), "L")
img = img.filter(ImageFilter.GaussianBlur(1.2))   # soften edges so sand slopes rather than shears
out = sys.argv[1] if len(sys.argv) > 1 else "island_castle.png"
img.save(out)
print("wrote", out, img.size)
