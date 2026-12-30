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
    failed = bool(losses)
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
    gross_shields = sum(r["grossShields"] != r["baseS"] for r in rows)
    print(f"Gross shields {gross_shields} differences")
    failed |= bool(gross_shields)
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
    gross_commerce = sum(map(different_tiles, rows))
    print(f"Gross commerce {gross_commerce} differences")
    failed |= bool(gross_commerce)
    if "tourist" in rows[0]:
        print(f"Tourism in {sum(int(r['tourist']) > 0 for r in rows)} cities")
        for stored, measured in [("science", "calcScience"), ("taxes", "calcTaxes"), ("luxGold", "calcLuxGold")]:
            diffs = [r for r in rows if r[stored] != r[measured]]
            failed |= bool(diffs)
            print(f"{stored}: {len(diffs)} differences, {sum(r['gold'] == r['calcGold'] for r in diffs)} with matching corruption")
        net = sum(int(r["netGold"]) != sum(int(r[k]) for k in ("calcScience", "calcTaxes", "calcLuxGold")) for r in rows)
        print(f"Net commerce: {net} differences")
        failed |= bool(net)
    for file_id, count in Counter(r["file"] for r in losses).items():
        print(f"  Save {file_id}: {count}")
    compare_repeated_cities(rows)
    if "nominalMaintenance" in rows[0]:
        # CITY records list active building costs even during a government exemption.
        exempt = [r for r in rows if r["chargesUpkeep"] == "False"]
        waived = sum(int(r["nominalMaintenance"]) for r in exempt)
        nominal = sum(r["maintenance"] != r["nominalMaintenance"] for r in rows)
        print(f"Nominal maintenance: {nominal} differences")
        failed |= bool(nominal)
        print(f"Exempt: {len(exempt)} cities, nominal {waived}, billed {sum(int(r['calcMaintenance']) for r in exempt)}")
        mismatches = sum(int(r["calcMaintenance"]) != (int(r["maintenance"]) if r["chargesUpkeep"] == "True" else 0)
                         for r in rows)
        print(f"Billed maintenance vs government rules: {mismatches} differences")
        failed |= bool(mismatches)
    else:
        mismatches = sum(r["maintenance"] != r["calcMaintenance"] for r in rows)
        print(f"calcMaintenance: {mismatches} differences")
        failed |= bool(mismatches)
    loaded = sum(r["mood"] != r["loadedMood"] for r in rows)
    print(f"loadedMood: {loaded} differences")
    failed |= bool(loaded)
    for stored in ("mood", "food", "eaten", "surplus", "culture", "accumulated", "netShields"):
        measured = "calc" + stored[0].upper() + stored[1:]
        if measured in rows[0]:
            mismatches = sum(r[stored] != r[measured] for r in rows)
            print(f"{measured}: {mismatches} differences")
            failed |= bool(mismatches)
    if "supportFromRules" in rows[0]:
        bills = {(r["file"], r["owner"]): r for r in rows}
        paid = sum(int(r["supportFromRules"]) > 0 for r in bills.values())
        mismatches = sum(r["supportFromRules"] != r["calcSupport"] for r in bills.values())
        print(f"Unit support vs save rules: {mismatches} differences in {len(bills)} budgets ({paid} nonzero)")
        failed |= bool(mismatches)
    # Turn zero may have no HIST sample. Estimate only for recorded positive values.
    nations = {(r["file"], r["owner"]): r for r in rows if int(r["power"]) > 0}
    if nations:
        error = sum(abs(int(r["power"]) - int(r["calcPower"])) for r in nations.values())
        recorded = sum(int(r["power"]) for r in nations.values())
        exact = sum(r["power"] == r["calcPower"] for r in nations.values())
        print(f"Power ({exact}/{len(nations)} exact): {error}/{recorded} = {error / recorded:.5%} weighted absolute error")
        # Diplomacy compares ranks. Only compare the same recorded subset
        # in each save, breaking ties by player slot. A live turn may have
        # progressed beyond HIST, so this is diagnostic like power above.
        by_save = defaultdict(list)
        for nation in nations.values():
            by_save[nation["file"]].append(nation)
        moved = 0
        for group in by_save.values():
            def order(field):
                return sorted(group, key=lambda r: (-int(r[field]), int(r["owner"])))
            moved += sum(a["owner"] != b["owner"] for a, b in zip(order("power"), order("calcPower")))
        print(f"Power ranks among recorded players: {moved} changes in {len(nations)} samples")
        # HIST is a turn boundary. A later VP change can explain why the live
        # state differs. Keep every recorded power in the total above.
        tracked = [r for r in nations.values() if r.get("histVP")]
        if tracked:
            changed = [r for r in tracked if r["histVP"] != r["liveVP"]]
            print(f"VP changed since HIST: {len(changed)}/{len(tracked)} tracked samples")
            for r in changed:
                print(f"  Save {r['file']}, turn {r['turn']}, owner {r['owner']}: "
                      f"VP {r['histVP']} -> {r['liveVP']}, power {r['power']} -> {r['calcPower']}")
    return not failed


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
    parser.add_argument("--check-economy", action="store_true",
                        help="Fail on city and budget discrepancies. History and route diagnostics are informational.")
    args = parser.parse_args()
    with args.report as report:
        rows = list(csv.DictReader(report, delimiter="\t"))
    if args.baseline:
        with args.baseline as baseline:
            compare_losses(list(csv.DictReader(baseline, delimiter="\t")), rows)
    if not summarize(rows) and args.check_economy:
        raise SystemExit(1)
