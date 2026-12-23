#!/usr/bin/env bash
# Turns the frames from record-demo.mjs into docs/images/demo.gif (needs ffmpeg).
set -euo pipefail
DIR=.demo-frames
OUT=${OUT:-docs/images/demo.gif}
WIDTH=${WIDTH:-960}
python3 - "$DIR" > "$DIR/list.txt" <<'PY'
import json, sys, os
d = sys.argv[1]
frames = json.load(open(os.path.join(d, "frames.json")))
for f in frames:
    print(f"file '{os.path.abspath(f['file'])}'\nduration {f['seconds']}")
print(f"file '{os.path.abspath(frames[-1]['file'])}'")
PY
ffmpeg -loglevel error -y -f concat -safe 0 -i "$DIR/list.txt" \
  -vf "fps=10,scale=${WIDTH}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4" \
  -loop 0 "$OUT"
ls -lh "$OUT"
