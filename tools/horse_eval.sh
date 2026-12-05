#!/bin/bash
# usage: tools/horse_eval.sh [MODEL.onnx] [SECONDS]
# Builds the run player, then measures how well the horses hold each asked pace: with the open-loop
# trot as a control and, when a model is installed, with the model.
# With MODEL.onnx given, that file is installed as the project's horse model first.
set -u

. "$(dirname "$0")/common.sh"
MODEL="${1:-}"
DURATION="${2:-15}"
PACES="3 5 7"
# Faster than the horse can run, so this pace measures its top speed.
FLAT_OUT=12
# A pace counts as held when the horses' average speed stays within this share of it.
TOLERANCE=0.10
LOGS="$ROOT/logs/horse-eval"
APP="$ROOT/Builds/HorseRun/HorseRun.app"
INSTALLED="$PROJECT/Assets/Horse/Horse.onnx"

mkdir -p "$LOGS"
cd "$ROOT" || exit 1

if [ -n "$MODEL" ]; then
    cp "$MODEL" "$INSTALLED" || exit 1
fi

unity HorseBuilder.BuildRunPlayer "$LOGS/build.log" -quit
status=$?
[ -d "$APP" ] || status=1
report "build run player" "$status" "Unity $EDITOR_VERSION"
[ "$status" -eq 0 ] || exit 1

# measure NAME PACE [player arguments]: prints the player's result line
measure() {
    local name="$1" pace="$2"
    shift 2
    rm -f "${LOGS:?}/${name:?}.csv"
    "$APP"/Contents/MacOS/* -batchmode -nographics -logFile - \
        -horseEval "$DURATION" -horsePace "$pace" -horseTrace "$LOGS/$name.csv" "$@" > "$LOGS/$name.log" 2>&1 &
    wait_or_kill $! 300
    grep -m1 -o '\[Horse\] eval.*' "$LOGS/$name.log"
    [ -s "$LOGS/$name.csv" ] && uv run -q python tools/gait_strip.py "$LOGS/$name.csv" "$LOGS/$name.png"
}

field() {
    echo "$1" | sed -n "s/.* $2=\([^ ]*\).*/\1/p"
}

# holds LINE: succeeds when no horse fell and the asked pace was held
holds() {
    awk -v off="$(field "$1" off)" -v falls="$(field "$1" falls)" -v limit="$TOLERANCE" \
        'BEGIN { exit !(off != "" && off + 0 < limit && falls + 0 == 0) }'
}

control="$(measure baseline 5 -horseBaseline)"
echo "${control:-no control result}"
[ -n "$control" ] && ! holds "$control"
report "open-loop trot fails to hold 5 m/s" $? "ran $(field "$control" speed) m/s, falls $(field "$control" falls)"

if [ -f "$INSTALLED" ]; then
    for pace in $PACES; do
        line="$(measure "pace$pace" "$pace")"
        echo "${line:-no result at $pace m/s}"
        holds "$line"
        report "model holds $pace m/s" $? "ran $(field "$line" speed) m/s, falls $(field "$line" falls)"
    done
    measure flatout "$FLAT_OUT"
fi

exit "$FAILED"
