"""Counts how often each racing situation happened in each of the six race stages over many finished races.

usage: python3 -I tools/stage_patterns.py FIELD.csv RACES [RACES ...] [--md OUT.md] [--csv OUT.csv] [--per-race OUT.csv]
"""
import argparse
import csv
import json
import sys
from collections import Counter
from pathlib import Path
from typing import Callable, Dict, List, NamedTuple, Optional, Tuple

BODY_LENGTH = 2.5
# The same cut points as RaceRecorder.StageAt: the leader's share of the distance.
AT_10, AT_40, AT_60, AT_80, AT_100 = 0.1, 0.4, 0.6, 0.8, 1.0
AT_90 = 0.9
SHARES = (AT_10, AT_40, AT_60, AT_80, AT_90, AT_100)
STAGE_LABELS = {0: "全体", 1: "S1 スタート", 2: "S2 隊列が決まる", 3: "S3 道中",
                4: "S4 3〜4コーナー", 5: "S5 最後の直線", 6: "S6 ゴール"}
STYLES = ["逃げ", "先行", "差し", "追込"]

# Gaps and spreads are in body lengths.
BREAKAWAY_GAP = 1
LONE_LEAD_GAP = 1
PACKED_SPREAD = 10
BIG_LEAD_GAP = 5
STRUNG_SPREAD = 20
MOVERS = 3
CLEAR_GAP = 3
CLUSTER_HORSES = 4
CLUSTER_LENGTHS = 2
LEVEL_GAP = 0.5
DUEL_GAP = 1
# A horse counts as at the rear when its rank is past this share of the field, and as up front when within the other one.
REAR_FROM = 2 / 3
TOP_UNTIL = 1 / 2
CLOSE_FINISH = 1
CLEAR_WIN = 3
HUGE_WIN = 10
LONGSHOT = 6


class FieldRow(NamedTuple):
    style: str
    popularity: Optional[int]


class Event(NamedTuple):
    t: float
    stage: int
    kind: str
    numbers: Tuple[int, ...]
    text: str


class Race(NamedTuple):
    name: str
    distance: int
    horse_count: int
    field: Dict[int, FieldRow]
    events: Tuple[Event, ...]
    # share of the distance -> (number, metres) of the running horses, front first, when the leader reached it
    snapshots: Dict[float, List[Tuple[int, float]]]
    finish_order: Tuple[int, ...]
    margin: float
    dnf: Tuple[int, ...]


class Situation(NamedTuple):
    stage: int
    id: str
    label: str
    definition: str
    detect: Callable[[Race], bool]
    needs_popularity: bool = False


def read_field(path):
    with open(path, encoding="utf-8-sig", newline="") as f:
        return {int(r["馬番"]): FieldRow(r["脚質"], int(r["人気"]) if r.get("人気") else None)
                for r in csv.DictReader(f)}


def read_events(path):
    with open(path, encoding="utf-8-sig", newline="") as f:
        return tuple(Event(float(r["t_s"]), int(r["stage"][1:]), r["kind"],
                           tuple(int(x) for x in r["numbers"].split()), r["text"])
                     for r in csv.DictReader(f))


def crossing(rows, leads, target):
    """Every horse's metres at the moment the leader first reached target, interpolated between two samples."""
    i = next((k for k, lead in enumerate(leads) if lead >= target), None)
    if i is None:
        raise ValueError(f"the leader never reached {target:.0f} m")
    if i == 0:
        return rows[0]
    fraction = (target - leads[i - 1]) / (leads[i] - leads[i - 1])
    return [a + (b - a) * fraction for a, b in zip(rows[i - 1], rows[i])]


def read_snapshots(path, distance, running):
    with open(path, encoding="utf-8-sig", newline="") as f:
        reader = csv.reader(f)
        header = next(reader)
        columns = [(int(name[1:]), i) for i, name in enumerate(header) if i and int(name[1:]) in running]
        rows = [[float(row[i]) for _, i in columns] for row in reader]
    leads = [max(row) for row in rows]
    numbers = [n for n, _ in columns]
    out = {}
    for share in SHARES:
        metres = crossing(rows, leads, distance * share)
        out[share] = sorted(zip(numbers, metres), key=lambda pair: -pair[1])
    return out


def load_race(folder, field):
    info = json.loads((folder / "race.json").read_text(encoding="utf-8"))
    horses = sorted(info["race"]["horses"], key=lambda h: h["finish"])
    dnf = tuple(d["number"] for d in info["dnf"])
    if any(field[h["number"]].style != h["style"] for h in horses) or len(horses) + len(dnf) != len(field):
        raise ValueError("the field file is not the one this race was run with")
    events = read_events(folder / "timeline.csv")
    if not any(e.kind == "Result" for e in events):
        raise ValueError("the timeline has no Result yet")
    finish_order = tuple(h["number"] for h in horses)
    distance = info["distance"]
    snapshots = read_snapshots(folder / "positions.csv", distance, set(finish_order))
    line = snapshots[AT_100]
    if len(line) < 2:
        raise ValueError("fewer than two horses ran")
    # The sampled order at the line can disagree with the finish order in a dead heat, so the winner stays finish 1.
    return Race(f"{folder.parent.name}/{folder.name}", distance, len(field), field, events, snapshots,
                finish_order, (line[0][1] - line[1][1]) / BODY_LENGTH, dnf)


def has(race, kind, stage):
    return any(e.kind == kind and e.stage == stage for e in race.events)


def movers(race, stage):
    return len({n for e in race.events if e.kind == "Move" and e.stage == stage for n in e.numbers})


def pace_says(race, word):
    return any(e.kind == "Pace" and word in e.text for e in race.events)


def gap12(race, share):
    runners = race.snapshots[share]
    return (runners[0][1] - runners[1][1]) / BODY_LENGTH


def spread(race, share):
    runners = race.snapshots[share]
    return (runners[0][1] - runners[-1][1]) / BODY_LENGTH


def ranks(race, share):
    return {n: i for i, (n, _) in enumerate(race.snapshots[share], 1)}


def winner_rank(race, share):
    return ranks(race, share)[race.finish_order[0]]


def bunched(race):
    runners = race.snapshots[AT_80]
    return sum((runners[0][1] - m) / BODY_LENGTH <= CLUSTER_LENGTHS for _, m in runners) >= CLUSTER_HORSES


def duel(race):
    near, line = race.snapshots[AT_90], race.snapshots[AT_100]
    same_pair = {n for n, _ in near[:2]} == {n for n, _ in line[:2]}
    return same_pair and gap12(race, AT_90) < DUEL_GAP and gap12(race, AT_100) < DUEL_GAP


def rear_to_front(race):
    behind, ahead = ranks(race, AT_60), ranks(race, AT_80)
    count = len(behind)
    return any(behind[n] / count > REAR_FROM and ahead[n] / count <= TOP_UNTIL for n in behind)


def winner_popularity(race):
    return race.field[race.finish_order[0]].popularity


SITUATIONS = [
    Situation(1, "s1_late_start", "出遅れ", "出遅れが1頭でもいる",
              lambda r: has(r, "LateStart", 1)),
    Situation(1, "s1_contest", "先行争い", "S1に先頭争いが起きる",
              lambda r: has(r, "Contest", 1)),
    Situation(1, "s1_breakaway", "1頭が抜け出す", f"10%地点で1位と2位が{BREAKAWAY_GAP}馬身以上",
              lambda r: gap12(r, AT_10) >= BREAKAWAY_GAP),
    Situation(2, "s2_lone_lead", "単騎逃げ", f"40%地点で1位と2位が{LONE_LEAD_GAP}馬身以上",
              lambda r: gap12(r, AT_40) >= LONE_LEAD_GAP),
    Situation(2, "s2_contest", "先頭争いが続く", "S2に先頭争いが起きる",
              lambda r: has(r, "Contest", 2)),
    Situation(2, "s2_packed", "一団", f"40%地点で先頭から最後方まで{PACKED_SPREAD}馬身以内",
              lambda r: spread(r, AT_40) <= PACKED_SPREAD),
    Situation(3, "s3_slow", "スローペース", "ペース表示が後傾（先頭の200mラップが後半のほうが速い）",
              lambda r: pace_says(r, "後傾")),
    Situation(3, "s3_high", "ハイペース", "ペース表示が前傾（先頭の200mラップが前半のほうが速い）",
              lambda r: pace_says(r, "前傾")),
    Situation(3, "s3_big_escape", "大逃げ", f"40%か60%地点で1位と2位が{BIG_LEAD_GAP}馬身以上",
              lambda r: max(gap12(r, AT_40), gap12(r, AT_60)) >= BIG_LEAD_GAP),
    Situation(3, "s3_strung_out", "縦長", f"60%地点で先頭から最後方まで{STRUNG_SPREAD}馬身以上",
              lambda r: spread(r, AT_60) >= STRUNG_SPREAD),
    Situation(3, "s3_packed", "一団", f"60%地点で先頭から最後方まで{PACKED_SPREAD}馬身以内",
              lambda r: spread(r, AT_60) <= PACKED_SPREAD),
    Situation(3, "s3_early_move", "早めに動く", "S3に仕掛ける馬がいる",
              lambda r: has(r, "Move", 3)),
    Situation(4, "s4_many_move", "3頭以上が仕掛ける", f"S4に{MOVERS}頭以上が仕掛ける",
              lambda r: movers(r, 4) >= MOVERS),
    Situation(4, "s4_lead_change", "先頭交代", "S4に先頭が替わる",
              lambda r: has(r, "LeadChange", 4)),
    Situation(4, "s4_level", "先頭が並ぶ", f"80%地点で1位と2位が{LEVEL_GAP}馬身未満",
              lambda r: gap12(r, AT_80) < LEVEL_GAP),
    Situation(4, "s4_rear_to_front", "後方から進出", "60%地点で後方3分の1の馬が80%地点で上位半分に入る",
              rear_to_front),
    Situation(5, "s5_clear", "抜けて直線へ", f"80%地点で1位と2位が{CLEAR_GAP}馬身以上",
              lambda r: gap12(r, AT_80) >= CLEAR_GAP),
    Situation(5, "s5_bunched", "団子で直線へ", f"80%地点で先頭から{CLUSTER_LENGTHS}馬身以内に{CLUSTER_HORSES}頭以上",
              bunched),
    Situation(5, "s5_lead_change", "直線で先頭交代", "S5に先頭が替わる",
              lambda r: has(r, "LeadChange", 5)),
    Situation(5, "s5_duel", "叩き合い", f"90%地点とゴールで同じ2頭が1位と2位、差がどちらも{DUEL_GAP}馬身未満",
              duel),
    Situation(5, "s5_pass", "かわす", "S5に追い抜きがある",
              lambda r: has(r, "Pass", 5)),
    Situation(5, "s5_fade", "失速する馬が出る", "S5に失速する馬がいる",
              lambda r: has(r, "Fade", 5)),
    Situation(6, "s6_wire_to_wire", "逃げ切り", "勝ち馬が80%地点で1位",
              lambda r: winner_rank(r, AT_80) == 1),
    Situation(6, "s6_closer_2_4", "差し切り", "勝ち馬が80%地点で2〜4位",
              lambda r: 2 <= winner_rank(r, AT_80) <= 4),
    Situation(6, "s6_from_behind", "追い込み", "勝ち馬が80%地点で5位以下",
              lambda r: winner_rank(r, AT_80) >= 5),
    Situation(6, "s6_photo", "写真判定級", "写真判定の記録がある",
              lambda r: has(r, "Photo", 6)),
    Situation(6, "s6_inside_1", "1馬身未満の決着", f"1着と2着が{CLOSE_FINISH}馬身未満",
              lambda r: r.margin < CLOSE_FINISH),
    Situation(6, "s6_3_or_more", "3馬身以上の差", f"1着と2着が{CLEAR_WIN}馬身以上",
              lambda r: r.margin >= CLEAR_WIN),
    Situation(6, "s6_huge", "大差", f"1着と2着が{HUGE_WIN}馬身以上",
              lambda r: r.margin >= HUGE_WIN),
    Situation(6, "s6_favourite_wins", "1番人気が勝つ", "勝ち馬の人気が1",
              lambda r: winner_popularity(r) == 1, needs_popularity=True),
    Situation(6, "s6_upset", "波乱", f"勝ち馬が{LONGSHOT}番人気以下",
              lambda r: winner_popularity(r) >= LONGSHOT, needs_popularity=True),
    Situation(0, "any_down", "落馬", "落馬が1頭でもいる",
              lambda r: any(e.kind == "Down" for e in r.events)),
]


def seed_folders(path):
    if path.name.startswith("seed-"):
        return [path]
    return sorted(path.glob("seed-*"), key=lambda p: (len(p.name), p.name))


def collect(paths, field):
    races, skipped = [], 0
    for path in paths:
        if not path.is_dir():
            sys.exit(f"{path} is not a folder")
        for folder in seed_folders(path):
            try:
                if not (folder / "race.json").exists():
                    raise ValueError("no race.json")
                races.append(load_race(folder, field))
            except (ValueError, KeyError, IndexError, OSError) as error:
                skipped += 1
                print(f"skipped {folder}: {error}")
    return races, skipped


def percent(count, total):
    return int(100 * count / total + 0.5)


def tally(races, situations):
    return {s.id: [s.detect(r) for r in races] for s in situations}


def table_rows(situations, flags, total):
    return [(STAGE_LABELS[s.stage], s.label, s.definition, f"{sum(flags[s.id])}/{total}",
             f"{percent(sum(flags[s.id]), total)}%") for s in situations]


def markdown(races, skipped, situations, left_out, flags):
    total = len(races)
    distances = ", ".join(f"{d}m" for d in sorted({r.distance for r in races}))
    horses = ", ".join(str(n) for n in sorted({r.horse_count for r in races}))
    lines = [f"集計 {total}レース / 距離 {distances} / 1レース{horses}頭 / 除外 {skipped}レース", "",
             "| ステージ | 状況 | 決め方 | 起きたレース | 割合 |", "| --- | --- | --- | --- | --- |"]
    lines += [f"| {' | '.join(row)} |" for row in table_rows(situations, flags, total)]
    if left_out:
        lines += ["", "人気の列がないため省略: " + "、".join(s.label for s in left_out)]
    winners = Counter(r.field[r.finish_order[0]].style for r in races)
    styles = STYLES + sorted(set(winners) - set(STYLES))
    lines += ["", "- 勝ち馬の脚質: " + " / ".join(f"{s} {winners[s]}" for s in styles)]
    if not left_out:
        favourites = sum(winner_popularity(r) == 1 for r in races)
        lines.append(f"- 1番人気の勝率: {favourites}/{total} ({percent(favourites, total)}%)")
    fallen = [len(r.dnf) for r in races]
    lines.append(f"- 落馬した馬: {sum(fallen)}頭 ({sum(1 for n in fallen if n)}レース)")
    return lines


def write_csv(path, header, rows):
    with open(path, "w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(header)
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description="Counts racing situations per race stage.")
    parser.add_argument("field", type=Path)
    parser.add_argument("races", type=Path, nargs="+")
    parser.add_argument("--md", type=Path)
    parser.add_argument("--csv", type=Path)
    parser.add_argument("--per-race", type=Path)
    args = parser.parse_args()
    field = read_field(args.field)
    races, skipped = collect(args.races, field)
    if not races:
        sys.exit("no finished races found")
    popular = any(row.popularity is not None for row in field.values())
    situations = [s for s in SITUATIONS if popular or not s.needs_popularity]
    left_out = [s for s in SITUATIONS if s not in situations]
    flags = tally(races, situations)
    lines = markdown(races, skipped, situations, left_out, flags)
    print("\n".join(lines))
    if args.md:
        args.md.write_text("\n".join(lines) + "\n", encoding="utf-8")
    if args.csv:
        write_csv(args.csv, ["ステージ", "状況", "決め方", "起きたレース", "割合"],
                  table_rows(situations, flags, len(races)))
    if args.per_race:
        write_csv(args.per_race, ["seed"] + [s.id for s in situations],
                  [[r.name] + [int(flags[s.id][i]) for s in situations] for i, r in enumerate(races)])


if __name__ == "__main__":
    main()
