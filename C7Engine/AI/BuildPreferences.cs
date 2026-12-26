using System.Collections.Generic;
using System.Linq;
using C7GameData;
using static C7GameData.Civilization;

namespace C7Engine.AI;

// The "civilization governor" of the editor: what the AI leading each
// civilization "should always try to build" and what it "should never build"
// (editor help, Build Often and Build Never). In the standard rules nobody
// has a "never", and the "often" lists give each civilization its character:
// the Zulu attackers, the English and Portuguese ships and trade.
//
// Culture and wonders have their own rules, see ChooseProducible.CultureScore
// and Forbidden. Ours: "often" makes a choice that is already worth making a
// quarter better, so that it never talks the AI into a useless one.
public static class BuildPreferences {
	public const float OftenFactor = 1.25f;

	public static IEnumerable<BuildKind> KindsOf(IProducible option) {
		if (option is UnitPrototype unit) {
			if (unit.isSettler) {
				yield return BuildKind.Settlers;
			} else if (unit.isWorker) {
				yield return BuildKind.Workers;
			} else if (unit.IsAirUnit()) {
				yield return BuildKind.AirUnits;
			} else if (unit.IsSeaUnit()) {
				yield return BuildKind.NavalUnits;
			} else if (unit.attack == 0 && unit.defense == 0 && unit.bombard > 0) {
				yield return BuildKind.Artillery;
			} else {
				if (unit.attack > 0 && unit.attack >= unit.defense) yield return BuildKind.OffensiveLandUnits;
				if (unit.defense > 0 && unit.defense >= unit.attack) yield return BuildKind.DefensiveLandUnits;
				if (unit.allTerrainAsRoads || unit.attack == 0 && unit.defense == 0 && unit.actions.Contains(UnitAction.Explore)) {
					yield return BuildKind.Exploration;
				}
			}
		} else if (option is Building building) {
			if (building.doublesCityGrowthRate || building.allowsCitySize2 || building.allowsCitySize3) yield return BuildKind.Growth;
			if (building.productionBonus > 0) yield return BuildKind.Production;
			if (building.contentFacesInCity > 0 || building.luxuryBonus > 0) yield return BuildKind.Happiness;
			if (building.researchBonus > 0) yield return BuildKind.Science;
			if (building.commerceBonus > 0) yield return BuildKind.Wealth;
			if (building.allowsWaterTrade || building.allowsAirTrade) yield return BuildKind.Trade;
		} else if (option is Inflow) {
			yield return BuildKind.Wealth;
		}
	}

	// Adjusts the score of an option; int.MinValue rules it out.
	public static float Apply(Player player, IProducible option, float score) {
		Civilization civ = player.civilization;
		if (player.isHuman || civ == null || score == int.MinValue || civ.buildOften.Count == 0 && civ.buildNever.Count == 0) {
			return score;
		}
		List<BuildKind> kinds = KindsOf(option).ToList();
		// A unit good at two things is ruled out only by a "never" for both.
		if (kinds.Count > 0 && kinds.All(civ.buildNever.Contains)) {
			return int.MinValue;
		}
		return score > 0 && kinds.Any(civ.buildOften.Contains) ? score * OftenFactor : score;
	}
}
