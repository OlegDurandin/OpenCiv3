"""Summarize a TSV from ConquestsSnapshotTest, counting each nation once per save."""
import argparse
import csv
from collections import Counter, defaultdict


def compare_repeated_cities(rows):
    # A slot can be reused. Require the same owner, location and model inputs.
    # These groups are diagnostic leads, not proof that saves share a campaign.
    inputs = ("owner", "slot", "x", "y", "rank", "distance", "gov", "capital",
              "connected", "roadAccess", "optimal", "reducers", "percent", "police",
              "wltkd", "corruption", "wasteRate", "grossGold", "grossShields",
              "calcGold", "calcWaste", "transition", "mood")
    if not set(inputs).issubset(rows[0]):
        return
    observations = defaultdict(list)
    for row in rows:
        observations[tuple(row[k] for k in inputs)].append(row)
    for group in observations.values():
        if len({(r["gold"], r["waste"]) for r in group}) > 1:
            first = group[0]
            details = ", ".join(f"save {r['file']} turn {r['turn']} = {r['gold']}/{r['waste']}" for r in group)
            print(f"Same model inputs, different stored commerce loss/waste (owner {first['owner']}, slot {first['slot']}): {details}")


def summarize(rows):
    if not rows:
        raise ValueError("No cities in snapshot")
    commerce = [r for r in rows if r["gold"] != r["calcGold"]]
    shields = [r for r in rows if r["waste"] != r["calcWaste"]]
    def losses_differ(r):
        return r["gold"] != r["calcGold"] or r["waste"] != r["calcWaste"]

    losses = [r for r in rows if losses_differ(r)]
    # TileCommerce includes the tourism bonus. Compare the tiles separately.
    def different_tiles(r):
        return int(r["grossGold"]) != int(r["baseG"]) - int(r.get("tourist", 0))

    different_base = sum(different_tiles(r) or r["grossShields"] != r["baseS"] for r in losses)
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
    if "rankSwapMatch" in rows[0]:
        tied = sum(int(r["rankPeers"]) > 0 for r in losses)
        swapped = sum(r["rankSwapMatch"] == "True" for r in losses)
        toggled = sum(r["celebrationMatch"] == "True" for r in losses)
        print(f"Discrepancies with a distance tie: {tied}, matching both cities after a rank swap: {swapped}")
        print(f"Discrepancies resolved by toggling celebration alone: {toggled}")
        if "celebrationRegression" in rows[0]:
            fixed = sum(r["wltkd"] == "True" and r["celebrationMatch"] == "True" for r in losses)
            broken = sum(r["celebrationRegression"] == "True" for r in rows)
            print(f"Ignoring active celebrations: {fixed} corrected, {broken} new discrepancies")
    if "globalGold" in rows[0]:
        global_losses = sum(r["gold"] != r["globalGold"] or r["waste"] != r["globalWaste"] for r in rows)
        print(f"Using only GAME difficulty: {global_losses} discrepant cities")
    if "route" in rows[0]:
        routes = [r for r in rows if int(r["route"]) >= 0 and int(r["capRoute"]) >= 0]
        def differs(r):
            return (r["connected"] == "True") != (r["route"] == r["capRoute"])
        if "roadAccess" in rows[0]:
            road_diff = sum((r["roadAccess"] == "True") != (r["route"] == r["capRoute"]) for r in routes)
            print(f"Road access vs TILE groups: {road_diff} differences in {len(routes)} cities")
        print(f"Capital connections {sum(map(differs, routes))} differences in {len(routes)} cities")
        print(f"Losses and connection both differ in {sum(differs(r) for r in routes if losses_differ(r))} cities")
    print(f"Gross commerce {sum(map(different_tiles, rows))} differences")
    if "tourist" in rows[0]:
        print(f"Tourism in {sum(int(r['tourist']) > 0 for r in rows)} cities")
        for stored, measured in [("science", "calcScience"), ("taxes", "calcTaxes"), ("luxGold", "calcLuxGold")]:
            diffs = [r for r in rows if r[stored] != r[measured]]
            print(f"{stored}: {len(diffs)} differences, {sum(r['gold'] == r['calcGold'] for r in diffs)} with matching corruption")
        net = sum(int(r["netGold"]) != sum(int(r[k]) for k in ("calcScience", "calcTaxes", "calcLuxGold")) for r in rows)
        print(f"Net commerce: {net} differences")
    for file_id, count in Counter(r["file"] for r in losses).items():
        print(f"  Save {file_id}: {count}")
    compare_repeated_cities(rows)
    if "nominalMaintenance" in rows[0]:
        # CITY records list active building costs even during a government exemption.
        exempt = [r for r in rows if r["chargesUpkeep"] == "False"]
        waived = sum(int(r["nominalMaintenance"]) for r in exempt)
        print(f"Nominal maintenance: {sum(r['maintenance'] != r['nominalMaintenance'] for r in rows)} differences")
        print(f"Exempt: {len(exempt)} cities, nominal {waived}, billed {sum(int(r['calcMaintenance']) for r in exempt)}")
    for stored, measured in [("mood", "loadedMood"), ("mood", "calcMood"), ("maintenance", "calcMaintenance")]:
        print(f"{measured}: {sum(r[stored] != r[measured] for r in rows)} differences")
    if "supportFromRules" in rows[0]:
        bills = {(r["file"], r["owner"]): r for r in rows}
        paid = sum(int(r["supportFromRules"]) > 0 for r in bills.values())
        mismatches = sum(r["supportFromRules"] != r["calcSupport"] for r in bills.values())
        print(f"Unit support vs save rules: {mismatches} differences in {len(bills)} budgets ({paid} nonzero)")
    # Turn zero may have no HIST sample. Estimate only for recorded positive values.
    nations = {(r["file"], r["owner"]): r for r in rows if int(r["power"]) > 0}
    if nations:
        error = sum(abs(int(r["power"]) - int(r["calcPower"])) for r in nations.values())
        recorded = sum(int(r["power"]) for r in nations.values())
        print(f"Power ({len(nations)} samples): {error}/{recorded} = {error / recorded:.2%} weighted absolute error")


def compare_losses(before, after):
    # Compare the same saves, even when a change reorders the city list.
    # Use stored yields and losses, never recalculated values, for identity.
    def index(rows):
        fields = ("file", "turn", "owner", "slot", "x", "y", "grossGold",
                  "grossShields", "gold", "waste")
        result = {tuple(row[k] for k in fields): row for row in rows}
        if len(result) != len(rows):
            raise ValueError("Duplicate city in snapshot")
        return result

    old, new = index(before), index(after)
    if old.keys() != new.keys():
        raise ValueError("Snapshots must cover the same saved cities and stored yields")
    for label, fields in (("Commerce", ("gold",)), ("Shields", ("waste",)), ("Either", ("gold", "waste"))):
        def mismatches(report):
            return {k for k, r in report.items()
                    if any(r[f] != r["calc" + f.capitalize()] for f in fields)}
        previous, current = mismatches(old), mismatches(new)
        print(f"{label} loss discrepancies {len(previous)} -> {len(current)}, "
              f"{len(previous - current)} corrected, {len(current - previous)} new")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=argparse.FileType("r", encoding="utf-8"))
    parser.add_argument("--baseline", type=argparse.FileType("r", encoding="utf-8"),
                        help="Earlier report for the same saves")
    args = parser.parse_args()
    with args.report as report:
        rows = list(csv.DictReader(report, delimiter="\t"))
    if args.baseline:
        with args.baseline as baseline:
            compare_losses(list(csv.DictReader(baseline, delimiter="\t")), rows)
    summarize(rows)
