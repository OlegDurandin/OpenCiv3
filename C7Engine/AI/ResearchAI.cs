using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7GameData.Save;

namespace C7Engine.AI;

// What an advance is worth to an AI beyond the units, resources, economy and
// governments DomesticAI.ResearchPriority counts: contentment, wonders, the
// workers, diplomacy, and the wonders of our own it would make useless.
//
// Ours, all of it: Firaxis never published how its AI chooses. The points are
// on the scale of ResearchPriority, where a required advance starts at 10 and
// a building that improves science is worth 6. They follow the state of the
// empire, so that a Cathedral is worth more to cities in unrest.
//
// Rebuilt at each decision. It looks only at what the player can know: its own
// empire, the rivals it has met, and which wonders the world has already seen.
internal sealed class ResearchAI {
	private readonly Player player;
	private readonly bool war;
	private readonly int rivals;
	private readonly int workers;
	private readonly double strained;
	private readonly double thirsty;
	private readonly double makingWealth;
	private readonly double polluted;
	private readonly double sickly;
	private readonly double unexplored;
	private readonly bool coastal;
	private readonly HashSet<Building> builtWonders;
	private readonly GameData game;
	private readonly HashSet<Tech> treasurePath = [];

	internal ResearchAI(Player player, GameData game, bool war) {
		this.player = player;
		this.game = game;
		if (ScenarioFlags.Enabled(game) && game.rules.CaptureAnyFlag) {
			void Include(Tech t) {
				if (t == null || player.knownTechs.Contains(t.id) || !treasurePath.Add(t)) return;
				foreach (var prerequisite in t.Prerequisites) Include(prerequisite);
			}
			foreach (var building in game.Buildings.Where(ScenarioAI.ProducesTreasure))
				Include(building.requiredTech);
		}
		this.war = war;
		rivals = game.GetKnownRivals(player).Count(p => p.isIncludedInGame && !PlayerRelationship.AtWar(player, p));
		workers = player.units.Count(u => u.unitType.isWorker);
		coastal = player.cities.Any(c => c.location.NeighborsOcean());
		strained = Share(c => c.isInCivilDisorder
			|| c.residents.Any(r => r.mood == CityResident.Mood.Unhappy || r.citizenType.Luxuries > 0)
			|| (player.luxuryRate >= 3 && c.residents.Count > 4));
		thirsty = Share(c => c.FoodGrowthPerTurn() < 2 && c.CanGrowPopulationBy(1, game));
		makingWealth = Share(c => c.itemBeingProduced is Inflow);
		polluted = Share(c => CityPollution.Points(c, player.rules, c.ActiveBuildings().ToList()) > 0);
		sickly = Share(c => c.residents.Any(r => r.tileWorked != Tile.NONE && r.tileWorked.overlayTerrainType.diseaseCuredBySanitation));
		unexplored = game.map.tiles.Count == 0 ? 0
			: Math.Max(0, 1 - (double)player.tileKnowledge.knownTiles.Count / game.map.tiles.Count);
		builtWonders = game.cities.SelectMany(c => c.constructed_buildings).Select(b => b.building)
			.Where(b => b.IsGreatWonder()).ToHashSet();
	}

	private double Share(Func<City, bool> affected) =>
		player.cities.Count == 0 ? 0 : (double)player.cities.Count(affected) / player.cities.Count;

	internal double Value(Tech tech, TechEffects effects) =>
		(treasurePath.Contains(tech) ? 24 : 0) + Buildings(effects) + Wonders(effects) + Abilities(tech) + Diplomacy(tech) - Losses(effects);

	private double Buildings(TechEffects effects) {
		var ordinary = effects.Buildings.Where(b => !b.IsGreatWonder() && !b.isSmallWonder && b.spaceshipPart == null).ToList();
		double value = 0;
		if (ordinary.Any(b => b.contentFacesInCity > 0 || b.increasesLuxuryTrade))
			value += 2 + 8 * strained;
		if (ordinary.Any(b => b.reducesWarWeariness) && war && player.government?.warWeariness > 0)
			value += 4;
		if (ordinary.Any(b => b.removesPopulationPollution || b.reducesBuildingPollution))
			value += 5 * polluted;
		if (ordinary.Any(b => b.allowsWaterTrade) && coastal)
			value += 3;
		if (war && ordinary.Any(b => b.providesWalls || b.airPower > 0 || b.navalDefenseBonus != null && coastal))
			value += 3;
		return value;
	}

	// The race for a wonder is lost once anyone has built it, and a few young
	// towns are hardly in it: they have settlers to build.
	private double Wonders(TechEffects effects) {
		double value = 0;
		foreach (Building wonder in effects.Buildings) {
			if (ChooseProducible.Forbidden(player, wonder) || VictoryPlan.Apollo(wonder)) continue;
			if (wonder.isSmallWonder) {
				value += 2;
			} else if (wonder.IsGreatWonder() && !builtWonders.Contains(wonder)) {
				value += 4 + (Contents(wonder) ? 5 * strained : 0) + EmpireWide(wonder);
			}
		}
		return Math.Min(12, value) * Math.Min(1, player.cities.Count / 8.0);
	}

	private static bool Contents(Building wonder) =>
		wonder.contentFacesInCity > 0 || wonder.contentFacesInAllCities > 0
		|| wonder.greatWonderProperties.buildingWithDoubledHappiness != null
		|| wonder.HasWonderFlag(SaveBuilding.WonderFlag.ReducesWarWearinessAllCities);

	private double EmpireWide(Building wonder) {
		var properties = wonder.greatWonderProperties;
		bool grants = properties.buildingGainedInEveryCity != null || properties.buildingGainedInEveryCityOnContinent != null;
		return (grants ? Math.Min(5, player.cities.Count / 2.0) : 0)
			+ (wonder.HasWonderFlag(SaveBuilding.WonderFlag.TwoFreeAdvances)
				|| wonder.HasWonderFlag(SaveBuilding.WonderFlag.GainAnyTechKnownByTwoCivs) && rivals > 1 ? 4 : 0);
	}

	private double Abilities(Tech tech) {
		double value = 0;
		if (tech.DoublesWorkerRate && workers > 0)
			value += 4 + Math.Min(4, workers / 4.0);
		if (tech.EnablesIrrigationEverywhere)
			value += 2 + 6 * thirsty;
		if (tech.DoublesWealthProduction)
			value += 1 + 6 * makingWealth;
		if (tech.DisablesDiseases)
			value += 4 * sickly;
		if (tech.RevealsWorldMap)
			value += 4 * unexplored;
		if (tech.EnablesMobilization && war)
			value += 4;
		if (tech.EnablesPrecisionBombing)
			value += war && player.units.Any(u => u.unitType.actions.Contains(UnitAction.PrecisionBombing)) ? 6 : 1;
		if (game.citizenTypes.Any(c => c.PrerequisiteTech == tech.id))
			value += 2;
		return value;
	}

	// None of it helps before we have met someone to deal with.
	private double Diplomacy(Tech tech) {
		if (rivals == 0) return 0;
		double value = 0;
		if (tech.EnablesRightOfPassage) value += 1;
		if (tech.EnablesMutualProtection) value += war ? 4 : 2;
		if (tech.EnablesTradeEmbargoes) value += war ? 3 : 1;
		if (tech.EnablesMapTrading) value += 1 + 2 * unexplored;
		// A contact is only ours to sell to somebody who lacks it.
		if (tech.EnablesCommunicationTrading && rivals > 1) value += 2;
		return value;
	}

	// The wonders the advance would make useless, if they still work for us.
	private double Losses(TechEffects effects) {
		double lost = 0;
		foreach (Building wonder in effects.ObsoleteBuildings.Where(b => player.OwnsBuilding(x => x == b)))
			lost += 4 + (wonder.greatWonderProperties != null ? EmpireWide(wonder) + (Contents(wonder) ? 5 * strained : 0) : 0);
		return Math.Min(10, lost);
	}
}
