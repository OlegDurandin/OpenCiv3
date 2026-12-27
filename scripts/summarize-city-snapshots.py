"""Summarize a TSV from ConquestsSnapshotTest, counting each nation once per save."""
import argparse
import csv
from collections import Counter


def summarize(rows):
    if not rows:
        raise ValueError("No cities in snapshot")
    commerce = [r for r in rows if r["gold"] != r["calcGold"]]
    shields = [r for r in rows if r["waste"] != r["calcWaste"]]
    def losses_differ(r):
        return r["gold"] != r["calcGold"] or r["waste"] != r["calcWaste"]

    losses = [r for r in rows if losses_differ(r)]
    different_base = sum(r["grossGold"] != r["baseG"] or r["grossShields"] != r["baseS"] for r in losses)
    print(f"Cities {len(rows)}, discrepant losses {len(losses)} (commerce {len(commerce)}, waste {len(shields)})")
    print(f"Of these, different gross yields {different_base}")
    for field, measured in [("gold", "calcGold"), ("waste", "calcWaste")]:
        deltas = [int(row[measured]) - int(row[field]) for row in rows]
        print(f"{field}: higher {sum(d > 0 for d in deltas)}, lower {sum(d < 0 for d in deltas)}, "
              f"max absolute difference {max(map(abs, deltas))}")
    print(f"Gross shields {sum(r['grossShields'] != r['baseS'] for r in rows)} differences")
    if "human" in rows[0]:
        for human, label in [("True", "Human"), ("False", "AI")]:
            total = sum(r["human"] == human for r in rows)
            mismatches = sum(r["human"] == human for r in losses)
            print(f"{label}: {mismatches} discrepancies in {total} cities")
    if "route" in rows[0]:
        routes = [r for r in rows if int(r["route"]) >= 0 and int(r["capRoute"]) >= 0]
        def differs(r):
            return (r["connected"] == "True") != (r["route"] == r["capRoute"])
        print(f"Capital connections {sum(map(differs, routes))} differences in {len(routes)} cities")
        print(f"Losses and connection both differ in {sum(differs(r) for r in routes if losses_differ(r))} cities")
        print(f"Gross commerce {sum(r['grossGold'] != r['baseG'] for r in rows)} differences")
    for file_id, count in Counter(r["file"] for r in losses).items():
        print(f"  Save {file_id}: {count}")
    if "nominalMaintenance" in rows[0]:
        # CITY records list active building costs even during a government exemption.
        exempt = [r for r in rows if r["chargesUpkeep"] == "False"]
        waived = sum(int(r["nominalMaintenance"]) for r in exempt)
        print(f"Nominal maintenance: {sum(r['maintenance'] != r['nominalMaintenance'] for r in rows)} differences")
        print(f"Exempt: {len(exempt)} cities, nominal {waived}, billed {sum(int(r['calcMaintenance']) for r in exempt)}")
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
