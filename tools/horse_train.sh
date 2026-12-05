#!/bin/bash
# usage: tools/horse_train.sh RUN_ID [mlagents-learn options]
# Builds the training player and trains the horse against it. Results land in results/RUN_ID.
set -u -o pipefail

. "$(dirname "$0")/common.sh"
RUN_ID="${1:?usage: tools/horse_train.sh RUN_ID [mlagents-learn options]}"
shift
LOGS="$ROOT/logs/horse-train"

mkdir -p "$LOGS"
cd "$ROOT" || exit 1

unity HorseBuilder.BuildTrainingPlayer "$LOGS/build.log" -quit
status=$?
[ -d "$ROOT/Builds/HorseTraining/HorseTraining.app" ] || status=1
report "build training player" "$status" "Unity $EDITOR_VERSION"
[ "$status" -eq 0 ] || exit 1

# caffeinate keeps the Mac from idle-sleeping for as long as the trainer runs.
caffeinate -i uv run mlagents-learn config/horse.yaml --run-id="$RUN_ID" "$@" 2>&1 | tee "$LOGS/$RUN_ID.log"
