# Shared by the scripts in this folder. Source it, do not run it.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/HorseRace"
EDITOR_VERSION="$(awk '/^m_EditorVersion:/ {print $2}' "$PROJECT/ProjectSettings/ProjectVersion.txt")"
UNITY="/Applications/Unity/Hub/Editor/$EDITOR_VERSION/Unity.app/Contents/MacOS/Unity"
FAILED=0

report() {
    local name="$1" status="$2" detail="$3"
    if [ "$status" -eq 0 ]; then
        echo "PASS  $name  $detail"
    else
        echo "FAIL  $name  $detail"
        FAILED=1
    fi
}

wait_or_kill() {
    local pid="$1" seconds="$2" ticks=0
    while kill -0 "$pid" 2>/dev/null; do
        if [ "$ticks" -ge "$((seconds * 2))" ]; then
            kill "$pid" 2>/dev/null
            wait "$pid" 2>/dev/null
            return 124
        fi
        sleep 0.5
        ticks=$((ticks + 1))
    done
    wait "$pid"
}

# unity METHOD LOGFILE [editor arguments]
unity() {
    local method="$1" log="$2"
    shift 2
    "$UNITY" -batchmode -projectPath "$PROJECT" -executeMethod "$method" -logFile "$log" "$@" &
    wait_or_kill $! 900
}
