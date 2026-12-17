#!/bin/bash
# Record the game window, with only the game's own sound, while the castle show runs.
# Writes examples/out/castle_show.mp4 (set OUT to change it; set SHOW to run something else).
cd "$(dirname "$0")/.."
W=$(xdotool search --name '^Sandcastle$' | tail -1)
eval $(xdotool getwindowgeometry --shell "$W")
OUT=${OUT:-examples/out/castle_show.mp4}
mkdir -p examples/out

# Route the game's sound through a private sink: it loops back to the speakers, and only it is recorded.
game_input() { pactl list sink-inputs | awk '/^Sink Input #/{id=substr($3,2)} /application.name = "Sandcastle.exe"/{print id}' | head -1; }
SPEAKERS=$(pactl list sink-inputs | awk -v id="$(game_input)" '/^Sink Input #/{cur=substr($3,2)} cur==id && /Sink:/{print $2}')
SINK_MOD=$(pactl load-module module-null-sink sink_name=sandcastle_rec sink_properties=device.description=Sandcastle-recording)
LOOP_MOD=$(pactl load-module module-loopback source=sandcastle_rec.monitor sink="$SPEAKERS" latency_msec=30)
pactl move-sink-input "$(game_input)" sandcastle_rec
restore() {
    pactl move-sink-input "$(game_input)" "$SPEAKERS" 2>/dev/null
    pactl unload-module "$LOOP_MOD" 2>/dev/null; pactl unload-module "$SINK_MOD" 2>/dev/null
}
trap restore EXIT

ffmpeg -loglevel error -y -thread_queue_size 1024 -f x11grab -draw_mouse 0 -framerate 30 -video_size ${WIDTH}x${HEIGHT} -i :0.0+${X},${Y} \
       -thread_queue_size 1024 -f pulse -i sandcastle_rec.monitor \
       -c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -c:a aac -b:a 160k "$OUT" < /dev/null &
FF=$!
sleep 2
${SHOW:-python3 -I examples/castle_show.py}
sleep 3
kill -INT $FF; wait $FF
ls -la "$OUT"
