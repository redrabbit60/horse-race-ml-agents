#!/bin/bash
# usage: tools/setup_check.sh
# Proves the whole chain on a tiny task: build a player, train against it, run the trained
# model inside Unity, and connect the editor to the trainer.
set -u

. "$(dirname "$0")/common.sh"
LOGS="$ROOT/logs/setup-check"
RUN_ID="setup-check"
EPISODES=400

mkdir -p "$LOGS"
cd "$ROOT" || exit 1

player_successes() {
    local app="$ROOT/Builds/$1/$1.app" log="$LOGS/$2.log"
    "$app"/Contents/MacOS/* -batchmode -nographics -logFile - > "$log" 2>&1 &
    wait_or_kill $! 120
    sed -n "s/.*\[SetupCheck\] inference success \([0-9]*\)\/$EPISODES.*/\1/p" "$log" | head -1
}

unity SetupCheckBuilder.BuildTrainingPlayer "$LOGS/build-training.log" -quit
status=$?
[ -d "$ROOT/Builds/SetupCheck/SetupCheck.app" ] || status=1
report "build training player" "$status" "Unity $EDITOR_VERSION"

uv run mlagents-learn config/setup_check.yaml --env=Builds/SetupCheck/SetupCheck.app \
    --run-id="$RUN_ID" --no-graphics --force > "$LOGS/train.log" 2>&1
status=$?
grep -q "Connected to Unity environment" "$LOGS/train.log" || status=1
reward="$(sed -n 's/.*Mean Reward: \(-*[0-9]*\.[0-9]*\)\. Std.*/\1/p' "$LOGS/train.log" | tail -1)"
awk -v r="${reward:-nan}" 'BEGIN { exit !(r + 0 >= 0.8) }' || status=1
report "train against player" "$status" "final mean reward ${reward:-none}, needs 0.8"

cp "results/$RUN_ID/SetupCheck.onnx" "$PROJECT/Assets/SetupCheck/SetupCheck.onnx" \
    && unity SetupCheckBuilder.BuildInferencePlayer "$LOGS/build-inference.log" -quit
report "build inference player" $? "model from results/$RUN_ID"

trained="$(player_successes SetupCheckInference inference)"
[ "${trained:-0}" -ge 380 ]
report "inference with trained model" $? "${trained:-no result}/$EPISODES episodes reach the target, needs 380"

control="$(player_successes SetupCheck control)"
[ -n "$control" ] && [ "$control" -le 100 ]
report "control without model" $? "${control:-no result}/$EPISODES, must stay under 100"

uv run mlagents-learn config/setup_check.yaml --run-id="$RUN_ID-editor" --force --timeout-wait 300 \
    > "$LOGS/editor-trainer.log" 2>&1 &
trainer=$!
ticks=0
until grep -q "Listening on port" "$LOGS/editor-trainer.log" 2>/dev/null || [ "$ticks" -ge 120 ]; do
    sleep 0.5
    ticks=$((ticks + 1))
done
unity SetupCheckBuilder.ProbeTrainerConnection "$LOGS/editor-probe.log"
status=$?
wait_or_kill "$trainer" 30
grep -q "Connected to Unity environment" "$LOGS/editor-trainer.log" || status=1
rm -rf "results/$RUN_ID-editor"
report "editor connects to trainer" "$status" "port 5004"

# The trainer speeds the editor up to 20x. That must not stay behind in the project settings.
grep -q '^  m_TimeScale: 1$' "$PROJECT/ProjectSettings/TimeManager.asset"
report "project time scale left at 1" $? "ProjectSettings/TimeManager.asset"

exit "$FAILED"
