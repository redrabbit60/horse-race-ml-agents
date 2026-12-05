"""Draw a side-view film strip and a footfall chart from a motion trace written by the run player.

usage: python tools/gait_strip.py TRACE.csv OUT.png
"""

import csv
import math
import sys

from PIL import Image, ImageDraw

LEGS = ["lf", "rf", "lh", "rh"]
CHART_ROWS = ["lh", "lf", "rf", "rh"]
LEG_COLOURS = {"lf": (40, 90, 200), "lh": (40, 90, 200), "rf": (210, 60, 50), "rh": (210, 60, 50)}
FRAME_EVERY = 4
COLUMNS = 12
CELL = (150, 130)
SCALE = 55.0
GROUND = 14
CHART_HEIGHT = 150
MARGIN = 40
TRUNK_RISE = 0.2
NECK = 0.8
NECK_LIFT = math.radians(45)


def load(path):
    with open(path, newline="") as handle:
        return [{key: float(value) for key, value in row.items()} for row in csv.DictReader(handle)]


def draw_frame(draw, origin, row):
    left, top = origin
    floor = top + CELL[1] - GROUND

    def point(z, y):
        return (left + CELL[0] / 2 + (z - row["trunk_z"]) * SCALE, floor - y * SCALE)

    draw.line([(left + 4, floor), (left + CELL[0] - 4, floor)], fill=(150, 150, 150), width=1)
    hind = ((row["lh_hip_z"] + row["rh_hip_z"]) / 2, (row["lh_hip_y"] + row["rh_hip_y"]) / 2 + TRUNK_RISE)
    fore = ((row["lf_hip_z"] + row["rf_hip_z"]) / 2, (row["lf_hip_y"] + row["rf_hip_y"]) / 2 + TRUNK_RISE)
    lift = math.radians(row["pitch"]) + NECK_LIFT
    head = (fore[0] + NECK * math.cos(lift), fore[1] + NECK * math.sin(lift))
    draw.line([point(*hind), point(*fore)], fill=(60, 60, 60), width=6)
    draw.line([point(*fore), point(*head)], fill=(60, 60, 60), width=4)
    for leg in LEGS:
        hip = point(row[f"{leg}_hip_z"], row[f"{leg}_hip_y"])
        knee = point(row[f"{leg}_knee_z"], row[f"{leg}_knee_y"])
        hoof = point(row[f"{leg}_hoof_z"], row[f"{leg}_hoof_y"])
        draw.line([hip, knee, hoof], fill=LEG_COLOURS[leg], width=2)
        if row[f"{leg}_down"]:
            draw.ellipse([hoof[0] - 3, hoof[1] - 3, hoof[0] + 3, hoof[1] + 3], fill=LEG_COLOURS[leg])
    draw.text((left + 4, top + 2), f"{row['t']:.2f}s", fill=(90, 90, 90))


def draw_chart(draw, top, width, rows):
    start, end = rows[0]["t"], rows[-1]["t"]
    span = max(end - start, 1e-6)
    lane = (CHART_HEIGHT - 30) / len(CHART_ROWS)
    for index, leg in enumerate(CHART_ROWS):
        y = top + 10 + index * lane
        draw.text((6, y + lane / 2 - 6), leg.upper(), fill=(60, 60, 60))
        for before, after in zip(rows, rows[1:]):
            if not before[f"{leg}_down"]:
                continue
            x0 = MARGIN + (before["t"] - start) / span * (width - MARGIN - 10)
            x1 = MARGIN + (after["t"] - start) / span * (width - MARGIN - 10)
            draw.rectangle([x0, y + 3, x1, y + lane - 3], fill=LEG_COLOURS[leg])
    draw.text((MARGIN, top + CHART_HEIGHT - 16), f"{start:.2f}s", fill=(90, 90, 90))
    draw.text((width - 60, top + CHART_HEIGHT - 16), f"{end:.2f}s", fill=(90, 90, 90))


def main(trace_path, image_path):
    rows = load(trace_path)
    frames = rows[::FRAME_EVERY]
    lines = math.ceil(len(frames) / COLUMNS)
    width = COLUMNS * CELL[0]
    image = Image.new("RGB", (width, lines * CELL[1] + CHART_HEIGHT), (255, 255, 255))
    draw = ImageDraw.Draw(image)
    for index, row in enumerate(frames):
        draw_frame(draw, ((index % COLUMNS) * CELL[0], (index // COLUMNS) * CELL[1]), row)
    draw_chart(draw, lines * CELL[1], width, rows)
    image.save(image_path)


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
