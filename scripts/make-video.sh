#!/usr/bin/env bash
# Turns the screencast frames from record-demo.mjs into docs/media/demo.mp4 (full quality, 30 fps)
# and docs/images/demo.gif (README, smaller and lighter). Needs ffmpeg with libx264.
set -euo pipefail
DIR=.demo-frames
MP4=${MP4:-docs/media/demo.mp4}
GIF=${GIF:-docs/images/demo.gif}
GIF_WIDTH=${GIF_WIDTH:-800}
GIF_FPS=${GIF_FPS:-10}
mkdir -p "$(dirname "$MP4")" "$(dirname "$GIF")"
python3 - "$DIR" > "$DIR/list.txt" <<'PY'
import json, sys, os
d = sys.argv[1]
frames = json.load(open(os.path.join(d, "frames.json")))
for f in frames:
    print(f"file '{os.path.abspath(f['file'])}'\nduration {max(f['seconds'], 0.001):.4f}")
print(f"file '{os.path.abspath(frames[-1]['file'])}'")
PY
ffmpeg -loglevel error -y -f concat -safe 0 -i "$DIR/list.txt" \
  -vf "fps=30,format=yuv420p" -c:v libx264 -preset slow -crf 21 -tune animation -movflags +faststart "$MP4"
ffmpeg -loglevel error -y -i "$MP4" \
  -vf "fps=${GIF_FPS},scale=${GIF_WIDTH}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=none:diff_mode=rectangle" \
  -loop 0 "$GIF"
ls -lh "$MP4" "$GIF"
ffprobe -v error -show_entries format=duration -of csv=p=0 "$MP4"
