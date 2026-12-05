#!/bin/bash
# usage: tools/race_run.sh FIELD.csv FIRST_SEED COUNT [DISTANCE] [TUNING.json]
# Runs COUNT headless races, seeds FIRST_SEED upwards, four at a time. Each race writes race.json, timeline.csv,
# positions.csv and player.log to logs/race/<field name>/seed-<n>/. Builds the race player first when it is
# missing or older than its sources.
set -u

. "$(dirname "$0")/common.sh"
FIELD="${1:?usage: race_run.sh FIELD.csv FIRST_SEED COUNT [DISTANCE] [TUNING.json]}"
FIRST="${2:?missing FIRST_SEED}"
COUNT="${3:?missing COUNT}"
DISTANCE="${4:-1000}"
TUNING="${5:-}"
PARALLEL=4
# Races are slow when other work shares the machine.
RACE_TIMEOUT=900
APP="$ROOT/Builds/Race/Race.app"
LOGS="$ROOT/logs/race"

cd "$ROOT" || exit 1
FIELD="$(cd "$(dirname "$FIELD")" && pwd)/$(basename "$FIELD")"
[ -f "$FIELD" ] || { echo "no field file $FIELD"; exit 1; }
if [ -n "$TUNING" ]; then
    TUNING="$(cd "$(dirname "$TUNING")" && pwd)/$(basename "$TUNING")"
    [ -f "$TUNING" ] || { echo "no tuning file $TUNING"; exit 1; }
fi
NAME="$(basename "$FIELD" .csv)"

# The player's own binary is the build stamp: the .app folder keeps its time when a build only rewrites files in it.
stale() {
    local binary
    binary="$(ls "$APP"/Contents/MacOS/* 2>/dev/null | head -1)"
    [ -n "$binary" ] || return 0
    [ -n "$(find "$PROJECT/Assets/Race" "$PROJECT/Assets/Horse" "$PROJECT/Assets/Editor/HorseBuilder.cs" \
        "$ROOT/races/field16.csv" "$ROOT/races/tuning.json" -type f ! -name '*.meta' -newer "$binary" 2>/dev/null | head -1)" ]
}

if stale; then
    mkdir -p "$LOGS"
    unity HorseBuilder.BuildRacePlayer "$LOGS/build.log" -quit
    status=$?
    [ -d "$APP" ] || status=1
    report "build race player" "$status" "Unity $EDITOR_VERSION, log $LOGS/build.log"
    [ "$status" -eq 0 ] || exit 1
fi

# race SEED: runs one race and leaves its files in the seed folder
race() {
    local seed="$1" dir="$LOGS/$NAME/seed-$1"
    rm -rf "${dir:?}"
    mkdir -p "$dir"
    "$APP"/Contents/MacOS/* -batchmode -nographics -logFile "$dir/player.log" \
        -raceField "$FIELD" -raceSeed "$seed" -raceDistance "$DISTANCE" -raceOut "$dir" ${TUNING:+-raceTuning "$TUNING"} > /dev/null 2>&1 &
    wait_or_kill $! "$RACE_TIMEOUT"
}

seed="$FIRST"
last=$((FIRST + COUNT - 1))
while [ "$seed" -le "$last" ]; do
    batch_end=$((seed + PARALLEL - 1))
    [ "$batch_end" -le "$last" ] || batch_end="$last"
    for s in $(seq "$seed" "$batch_end"); do
        race "$s" &
    done
    wait
    for s in $(seq "$seed" "$batch_end"); do
        line="$(grep -m1 -o '\[Race\] result.*' "$LOGS/$NAME/seed-$s/player.log" 2>/dev/null)"
        if [ -n "$line" ]; then
            echo "$line"
        else
            echo "FAIL  no result for seed $s, see $LOGS/$NAME/seed-$s/player.log"
            FAILED=1
        fi
    done
    seed=$((batch_end + 1))
done

exit "$FAILED"
