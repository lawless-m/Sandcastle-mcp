#!/bin/bash
# Restart Sandcastle (full game, Steam app 3216520) and open a saved beach through the bridge.
# Usage: restart_game.sh [save-index]   (default 0, as listed by the bridge's /saves; a new beach if none)
set -u
APP=3216520
BRIDGE=http://127.0.0.1:7777
SAVE=${1:-0}

running() { pgrep -f '^[A-Z]:\\.*\\Sandcastle\\Sandcastle\.exe$' >/dev/null; }

if running; then
  echo "closing game"
  xdotool search --name '^Sandcastle$' windowclose 2>/dev/null
  for _ in $(seq 1 30); do running || break; sleep 1; done
  if running; then
    echo "game did not close; ending it"
    pkill -f '^[A-Z]:\\.*\\Sandcastle\\Sandcastle\.exe$'
    sleep 3
  fi
fi

echo "launching"
steam -applaunch "$APP" >/dev/null 2>&1 &

echo -n "waiting for bridge"
for _ in $(seq 1 180); do
  curl -s -m 2 "$BRIDGE/state" >/dev/null && break
  echo -n .; sleep 1
done
echo

# Let the main menu settle before loading.
sleep 5
SAVES=$(curl -s -m 5 "$BRIDGE/saves")
echo "saves: $SAVES"
if echo "$SAVES" | grep -q '"saves":\[\]'; then
  echo "new:   $(curl -s -m 10 "$BRIDGE/new")"
else
  echo "load:  $(curl -s -m 10 "$BRIDGE/load?i=$SAVE")"
  sleep 5
  echo "play:  $(curl -s -m 10 "$BRIDGE/play")"
fi

echo -n "waiting for beach"
for _ in $(seq 1 90); do
  curl -s -m 2 "$BRIDGE/state" | grep -q '"phase":"Play"' && { echo; echo "on the beach: $(curl -s "$BRIDGE/state")"; exit 0; }
  echo -n .; sleep 1
done
echo
echo "did not reach a beach; state: $(curl -s -m 2 "$BRIDGE/state")"
exit 1
