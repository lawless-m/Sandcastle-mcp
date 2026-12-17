#!/bin/bash
# Rebuild Claude's castle with the player's tools, then save it.
set -e
cd "$(dirname "$0")"
python3 -I build_moat.py
sed -i 's|transform_scale\&value=[0-9.]*|transform_scale\&value=1|' build_towers.py; python3 -I build_towers.py
python3 -I build_walls.py WallSimple 0.35 0.3
python3 -I build_walls.py CrenelationSimple 0.25 0.3
sed -i 's|transform_scale\&value=[0-9.]*|transform_scale\&value=0.8|' build_towers.py; python3 -I build_towers.py
curl -s 'http://127.0.0.1:7777/save?name=Claude%20Castle'; echo
