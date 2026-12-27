"""Summarize a TSV from ConquestsSnapshotTest, counting each nation once per save."""
import argparse
import csv
from collections import Counter


def summarize(rows):
    if not rows:
        raise ValueError("No cities in snapshot")
    commerce = [r for r in rows if r["gold"] != r["calcGold"]]
    shields = [r for r in rows if r["waste"] != r["calcWaste"]]
    losses = [r for r in rows if r["gold"] != r["calcGold"] or r["waste"] != r["calcWaste"]]
    different_base = sum(r["grossGold"] != r["baseG"] or r["grossShields"] != r["baseS"] for r in losses)
    print(f"Cities {len(rows)}, discrepant losses {len(losses)} (commerce {len(commerce)}, waste {len(shields)})")
    print(f"Of these, different gross yields {different_base}")
    if "route" in rows[0]:
        routes = [r for r in rows if int(r["route"]) >= 0 and int(r["capRoute"]) >= 0]
        def differs(r):
            return (r["connected"] == "True") != (r["route"] == r["capRoute"])
        print(f"Capital connections {sum(map(differs, routes))} differences in {len(routes)} cities")
        print(f"Gross commerce {sum(r['grossGold'] != r['baseG'] for r in rows)} differences")
    for file_id, count in Counter(r["file"] for r in losses).items():
        print(f"  Save {file_id}: {count}")
    for stored, measured in [("mood", "loadedMood"), ("mood", "calcMood"), ("maintenance", "calcMaintenance")]:
        print(f"{measured}: {sum(r[stored] != r[measured] for r in rows)} differences")
    # Turn zero may have no HIST sample. Estimate only for recorded positive values.
    nations = {(r["file"], r["owner"]): r for r in rows if int(r["power"]) > 0}
    if nations:
        error = sum(abs(int(r["power"]) - int(r["calcPower"])) for r in nations.values())
        recorded = sum(int(r["power"]) for r in nations.values())
        print(f"Power ({len(nations)} samples): {error}/{recorded} = {error / recorded:.2%} weighted absolute error")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=argparse.FileType("r", encoding="utf-8"))
    with parser.parse_args().report as report:
        summarize(list(csv.DictReader(report, delimiter="\t")))
