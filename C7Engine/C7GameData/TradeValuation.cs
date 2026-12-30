using System;
using System.Linq;
using C7Engine;
using C7GameData.Save;

namespace C7GameData;

// Base prices before payments, diplomatic agreements and credit checks.
// A shipment, advance or map is valued in the recipient's circumstances.
public static partial class Trade {
	private static bool Living(Player p) => p.isIncludedInGame && !p.defeated && !p.isBarbarians;

	// Conquests 0x449610. Only a human buyer pays extra for exclusive
	// knowledge of a land square. A territory map covers the seller's land.
	public static int MapValue(GameData game, Player seller, Player buyer, bool territory) {
		int points = 0;
		var rivals = buyer.isHuman ? game.players.Where(p => Living(p) && p != seller && p != buyer).ToArray() : null;
		var chart = territory ? TerritoryOf(seller) : seller.tileKnowledge.knownTiles;
		foreach (var tile in chart) {
			if (buyer.tileKnowledge.isTileKnown(tile)) continue;
			if (tile.IsWater()) {
				points++;
				continue;
			}
			points += 4;
			if (rivals != null && !rivals.Any(p => p.tileKnowledge.isTileKnown(tile))) points += 8;
		}
		return points > 0 ? Math.Max(1, points / 16) : 0;
	}

	// Marginal happiness, capped at four extra happy citizens per luxury.
	private static int LuxuryPrice(GameData game, Player buyer, int scarcity) {
		if (buyer.cities.Count == 0) return 0;
		var network = game.GetTradeNetwork();
		int owned = game.Resources.Count(r => r.Category == ResourceCategory.LUXURY && network.CapitalHasAccess(buyer, r));
		int bonus = Math.Min(3, owned / 2);
		int faces = buyer.cities.Count;
		if (bonus > 0)
			faces += bonus * buyer.cities.Count(c => c.ActiveBuildings().Any(b => b.increasesLuxuryTrade));
		return (faces + scarcity + 1) / 2;
	}

	// Strategic inputs are valued by the eligible uses in the scenario.
	// Count a use only once even if the resource occurs in multiple slots.
	private static int StrategicPrice(GameData game, Resource resource, Player buyer, int scarcity) {
		int uses = game.Terraforms.Count(t => t.RequiredResources.Contains(resource) && buyer.HasTech(t.RequiredTech));
		int era = Math.Max(0, buyer.EraIndex());
		bool Current(Tech tech) => tech != null && EraUtils.GetEraIndex(tech.EraCivilopediaName) == era;
		foreach (var b in game.Buildings) {
			if (!b.requiredResources.Contains(resource) || !buyer.HasRequiredTechnology(b) || !b.IsActiveFor(buyer)
				|| (b.IsGreatWonder() && game.GreatWondersBuilt.Contains(b.name))
				|| (b.spaceshipPart != null && (!SpaceRace.Enabled(game) || SpaceRace.HasPart(buyer, b)))) continue;
			uses += Current(b.requiredTech) ? 1 + era : 1;
		}
		foreach (var u in game.unitPrototypes) {
			if (!u.requiredResources.Contains(resource) || !buyer.HasRequiredTechnology(u)
				|| u.unproducible || !u.producibleBy.Contains(buyer.civilization)) continue;
			uses++;
			if (Current(u.requiredTech)) uses += era + (u.IsLandUnit() ? 1 : 0);
		}
		return uses > 0 ? uses * (buyer.cities.Count / 3 + 1) + 2 * scarcity : 0;
	}

	public static int ResourceValue(GameData game, Resource resource, Player buyer) {
		if (game.GetTradeNetwork().CapitalHasAccess(buyer, resource)) return 0;
		// CONT.ResourceCounts is the number of deposits on the entire map.
		int count = game.GetTradeNetwork().Deposits(game.map, resource);
		int scarcity = Math.Max(0, game.players.Count(Living) - count - 1);
		int perTurn = resource.Category switch {
			ResourceCategory.LUXURY => LuxuryPrice(game, buyer, scarcity),
			ResourceCategory.STRATEGIC => StrategicPrice(game, resource, buyer, scarcity),
			_ => 0
		};
		return perTurn * DealDuration(game);
	}

	// Conquests 0x448c70, trade branch. The base includes the full
	// research cost. Apply the remaining fraction to the whole valuation,
	// after bonuses for a monopoly, governments and spaceship projects.
	public static int TechnologyValue(GameData game, Tech tech, Player buyer) {
		int cost = game.FullTechCostFor(tech, buyer);
		int weight = 40;
		if (tech.EnablesDiplomats) weight += 2;
		if (tech.EnablesIrrigationEverywhere) weight += 4;
		if (tech.EnablesBridges) weight += 2;
		if (tech.DisablesDiseases) weight += 4;
		if (tech.EnablesConscription) weight++;
		if (tech.EnablesMobilization) weight++;
		if (tech.EnablesRecycling) weight++;
		if (tech.EnablesPrecisionBombing) weight++;
		if (tech.EnablesMutualProtection) weight += 2;
		if (tech.EnablesRightOfPassage) weight += 2;
		if (tech.EnablesMilitaryAlliances) weight += 2;
		if (tech.EnablesTradeEmbargoes) weight += 2;
		if (tech.DoublesWealthProduction) weight += 2;
		if (tech.EnablesTradeOverSea) weight += 4;
		if (tech.EnablesTradeOverOcean) weight += 8;
		if (tech.EnablesMapTrading) weight += 2;
		if (tech.EnablesCommunicationTrading) weight += 2;
		if (tech.RequiredForEraAdvancement) weight++;
		if (tech.DoublesWorkerRate) weight += 8;

		bool optional = !tech.RequiredForEraAdvancement;
		bool space = false;
		var effects = new TechEffects(game, tech, buyer.civilization);
		weight += effects.WorkerActions.Count + 16 * effects.Resources.Count + effects.LeadsTo.Count
			+ effects.Governments.Count + 2 * game.citizenTypes.Count(c => c.PrerequisiteTech == tech.id);
		if (SpaceRace.Enabled(game)) {
			int parts = game.Buildings.Count(b => b.spaceshipPart != null && (b.requiredTech == tech
				|| (b.requiredTech != null && b.requiredTech.Prerequisites.Contains(tech))));
			space = parts > 0;
			weight += parts;
		}
		foreach (var unit in effects.Units) {
			bool defense = unit.flags.Contains(SaveUnitPrototype.Flag.AIDefense);
			if (defense || unit.flags.Contains(SaveUnitPrototype.Flag.AIOffense)) {
				optional = false;
				weight += unit.requiredResources.Count == 0 ? 10 : 6;
			} else weight += 2;
			if (defense && !buyer.units.Any(u => u.unitType.flags.Contains(SaveUnitPrototype.Flag.AIDefense))) weight += 4;
			if (unit.flags.Contains(SaveUnitPrototype.Flag.AINavalTransport)
				&& !buyer.units.Any(u => u.unitType.flags.Contains(SaveUnitPrototype.Flag.AINavalTransport))) weight += 4;
		}
		foreach (var building in effects.Buildings) {
			if (building.IsGreatWonder() && game.GreatWondersBuilt.Contains(building.name)) continue;
			weight += building.IsGreatWonder() ? 6 : 2;
			if (building.allowsCitySize2 || building.allowsCitySize3) weight += 4;
			weight += buyer.civilization.FlavorAffinity(building.ToSaveBuilding()?.Flavors ?? 0) - 50;
		}

		long value = weight + (long)cost;
		if (effects.Governments.Count > 0) value *= 2;
		if (space) value *= 2;
		int known = game.players.Count(p => p != buyer && Living(p)
			&& buyer.playerRelationships.ContainsKey(p.id) && p.HasTech(tech.id));
		if (known < 2) value *= 2;
		if (buyer.currentlyResearchedTech == tech.id)
			value = value * Math.Max(0, cost - buyer.beakers) / cost;
		value = value * 2 / 3;
		int flavors = tech.ToSaveTech()?.Flavors ?? 0;
		int affinity = buyer.civilization.FlavorAffinity(flavors);
		if (affinity >= 90) optional = false;
		// Preserve Conquests' single-precision constants and truncate
		// after applying the multiplier, before the optional-tech discount.
		double factor = affinity >= 100 ? 1.5 : flavors == 0 ? 1 : affinity * affinity * (double)0.0001f;
		value = (long)(value * (0.3f + factor));
		if (optional) value = value * 2 / 3;
		return (int)Math.Clamp(value, 10, int.MaxValue);
	}
}
