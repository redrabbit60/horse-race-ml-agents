"""Measures the shape of 200 m laps the same way for real races and for simulated ones.

usage: python3 tools/lap_shape.py [case ...]
  Prints the real races in races/real_laps.csv by distance, then every named case under logs/race.
"""
import csv
import json
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REAL_LAPS = ROOT / "races" / "real_laps.csv"
RACE_LOGS = ROOT / "logs" / "race"
# The final 200 m of every real race in races/real_laps.csv is at least this much slower than its fastest 200 m.
FADE_MARGIN = 1.03
# Below this many laps a race has no middle to compare the run-in with.
KICK_MIN_LAPS = 7
FRONT, EVEN, BACK = "前傾（ハイペース）", "平均ペース", "後傾（スローペース）"


def pace(laps):
    """Mean of the first n // 2 laps against the mean of the rest. Within 0.25 s either way the pace is even."""
    half = len(laps) // 2
    diff = round(sum(laps[:half]) / half - sum(laps[half:]) / (len(laps) - half), 2)
    return diff, FRONT if diff < -0.25 else (BACK if diff > 0.25 else EVEN)


def shape(splits):
    """fade: final 200 m over the fastest lap after the first. late_kick: the three laps before the final one beat the middle laps,
    which leave out the start and the scramble for position in the second 200 m."""
    n = len(splits)
    fastest = min(splits[1:])
    late_kick = None
    if n >= KICK_MIN_LAPS:
        middle = splits[2:n - 4]
        late_kick = sum(splits[n - 4:n - 1]) / 3 < sum(middle) / len(middle)
    return {
        "fade": splits[-1] / fastest,
        "slower_than_previous": splits[-1] > splits[-2],
        "fastest_lap": splits.index(fastest) + 1,
        "late_kick": late_kick,
    }


def splits_of(race):
    """Time the leader took over each 200 m, as an official ハロンタイム row gives it."""
    horses = race["race"]["horses"]
    out, before = [], 0.0
    for k in range(len(horses[0]["laps"])):
        first = min(sum(h["laps"][:k + 1]) for h in horses)
        out.append(round(first - before, 3))
        before = first
    return out


def measure(race, name):
    splits = splits_of(race)
    diff, label = pace(splits)
    return {"name": name, "distance": len(splits) * 200, "splits": splits, "diff": diff, "label": label, **shape(splits)}


def real_races():
    with open(REAL_LAPS, encoding="utf-8") as f:
        for row in csv.DictReader(f):
            laps = [float(x) for x in row["laps"].split("-")]
            diff, label = pace(laps)
            yield {"name": f"{row['race']} {row['year']}", "distance": int(row["distance_m"]), "splits": laps,
                   "diff": diff, "label": label, **shape(laps)}


def simulated(case):
    for path in sorted(RACE_LOGS.glob(f"{case}/seed-*/race.json"), key=lambda p: int(p.parent.name[5:])):
        with open(path, encoding="utf-8") as f:
            yield measure(json.load(f), f"{case} {path.parent.name}")


def share(races, key):
    """Share of the races where a yes-or-no measure holds, among the races it applies to."""
    known = [r[key] for r in races if r[key] is not None]
    return sum(known) / len(known) if known else float("nan"), len(known)


def summary(races):
    labels = Counter(r["label"] for r in races)
    count = len(races)
    return {
        "races": count,
        "front": labels[FRONT], "even": labels[EVEN], "back": labels[BACK],
        "faded": sum(r["fade"] >= FADE_MARGIN for r in races),
        "slower_than_previous": sum(r["slower_than_previous"] for r in races),
        "late_kick": share(races, "late_kick"),
        "mean_diff": sum(r["diff"] for r in races) / count if count else float("nan"),
        "mean_fade": sum(r["fade"] for r in races) / count if count else float("nan"),
    }


def print_rows(title, groups):
    print(f"\n{title}")
    print(f"  {'group':22s} races  前傾 平均 後傾  fade>=3% slower_than_prev  late_kick  mean_diff  mean_fade")
    for name, races in groups:
        s = summary(races)
        kick, known = s["late_kick"]
        kick_text = f"{round(kick * known)}/{known}" if known else "-"
        print(f"  {name:22s} {s['races']:5d}  {s['front']:4d} {s['even']:4d} {s['back']:4d}  {s['faded']:8d} "
              f"{s['slower_than_previous']:16d}  {kick_text:>9s}  {s['mean_diff']:+9.2f}  {s['mean_fade']:9.3f}")


def main():
    real = list(real_races())
    distances = sorted({r["distance"] for r in real})
    print_rows("real races (races/real_laps.csv)",
               [(f"{d} m", [r for r in real if r["distance"] == d]) for d in distances] + [("all", real)])
    cases = sys.argv[1:]
    if cases:
        print_rows("simulated races (logs/race)", [(c, list(simulated(c))) for c in cases])
        for case in cases:
            for r in simulated(case):
                print(f"  {r['name']:28s} {'-'.join(f'{x:.1f}' for x in r['splits'])}  {r['label']}  fade {r['fade']:.3f}")


if __name__ == "__main__":
    main()
