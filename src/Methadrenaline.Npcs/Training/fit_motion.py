"""Fit movement transitions from ESTA CS:GO tournament replays (CC BY-SA 4.0).
Only anonymous aggregate counts and turn quantiles are written.
"""

from collections import Counter
import json
import lzma
from math import atan2, degrees, hypot
from pathlib import Path
from urllib.request import urlopen


REVISION = "0e81f74d480689a83f6e1e90835c1eb6f7aa0de2"
REPOSITORY = "https://raw.githubusercontent.com/pnxenopoulos/esta/"
DEMOS = [
    "11127df1-dd9d-4843-a102-3c7378deed1d",
    "249fbaaa-1f28-4673-8e2a-e2a503c495ce",
    "4b18ecf7-6e68-4e60-ba0b-520cadf37ee2",
    "6558ac6d-9f02-4c6c-aa51-c554ed08bf85",
    "933c40a0-8862-4ec1-a5e2-7494e17f2e4a",
    "b2e63eed-d768-4748-84c8-3a384848d2b2",
    "c707514f-6eda-4e43-ade5-2a3056cfb38f",
    "eb8e4cef-46bd-46e5-ba8f-9f337cc27772",
]
PAUSE, WALK, RUN, STRAFE, BACK, CROUCH = range(6)


def angle_delta(angle):
    return abs((angle + 180) % 360 - 180)


def style(x, y, yaw, slow, ducked):
    speed = hypot(x, y)
    if speed < 25:
        return PAUSE
    if ducked:
        return CROUCH
    angle = angle_delta(degrees(atan2(y, x)) - yaw)
    if angle >= 125:
        return BACK
    if angle >= 50:
        return STRAFE
    return WALK if slow or speed < 135 else RUN


def fit():
    transitions = [Counter() for _ in range(6)]
    turns = [list() for _ in range(6)]
    for demo in DEMOS:
        with urlopen(f"{REPOSITORY}{REVISION}/data/lan/{demo}.json.xz", timeout=30) as stream:
            match = json.loads(lzma.decompress(stream.read()))
        tick_rate = match["tickRate"]
        for game_round in match["gameRounds"]:
            previous = {}
            previous_tick = 0
            for frame in game_round.get("frames") or ():
                if frame.get("isKillFrame"):
                    continue
                elapsed = (frame["tick"] - previous_tick) / tick_rate
                current = {}
                for side in ("ct", "t"):
                    for player in frame[side]["players"] or ():
                        if not player["isAlive"] or player["isAirborne"]:
                            continue
                        category = style(
                            player["velocityX"], player["velocityY"], player["viewX"],
                            player["isWalking"], player["isDucking"],
                        )
                        slot = player["steamID"]  # Ephemeral join key within this round.
                        if .45 <= elapsed <= .55 and slot in previous:
                            last_category, last_yaw = previous[slot]
                            transitions[last_category][category] += 1
                            turns[category].append(angle_delta(player["viewX"] - last_yaw) / elapsed)
                        current[slot] = (category, player["viewX"])
                previous = current
                previous_tick = frame["tick"]
    rows = []
    for row in transitions:
        rows.append([row[i] for i in range(6)])
    quantiles = []
    for observations in turns:
        observations.sort()
        quantiles.append([round(observations[int((len(observations)-1)*q)], 1) for q in (.50, .85, .95)])
    return rows, quantiles


if __name__ == "__main__":
    matrix, rates = fit()
    path = Path(__file__).resolve().parents[1] / "MotionCalibration.txt"
    source = [
        "# Esports Trajectories & Actions (ESTA), Peter Xenopoulos and coauthors",
        "# https://github.com/pnxenopoulos/esta ; CC BY-SA 4.0",
        "# Aggregate counts only. Pause Walk Run Strafe Back Crouch.",
        "# Six transition rows, then median/85th/95th percentiles of degrees/second.",
        *[" ".join(map(str, row)) for row in matrix],
        *[" ".join(map(str, row)) for row in rates],
    ]
    path.write_text("\n".join(source) + "\n", encoding="ascii")
    print(f"{sum(map(sum, matrix)):,} transitions from {len(DEMOS)} demos")
