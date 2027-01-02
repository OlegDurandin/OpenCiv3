using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Serilog;

namespace C7GameData;

// The effects of the great wonders' flags (the editor's "Miscellaneous
// Effects (Wonder Flags)" help, and the Civilopedia's text for each wonder).
// Other wonder effects live where they act: the ship movement, the army
// flags, corruption, the space race and so on.
public static class WonderEffects {
	private static readonly ILogger log = Log.ForContext(typeof(WonderEffects));

	// "Doubles Combat Strength vs Barbarians" (the Great Wall). The
	// Civilopedia: "doubles the strength of units fighting barbarians"; the
	// editor help says the defence of the wonder's city. We follow the
	// Civilopedia: the owner's units, attacking or defending.
	public static readonly StrengthBonus VersusBarbariansBonus = new("Great Wall vs barbarians", 1.0);

	private static bool Has(Player player, SaveBuilding.WonderFlag flag) {
		return player != null && player.OwnsBuilding(b => b.HasWonderFlag(flag));
	}

	public static bool DoublesCombatVersusBarbarians(Player player) {
		return Has(player, SaveBuilding.WonderFlag.DoubleCombatVsBarbarians);
	}

	// "Doubles City Defenses" (Hadrian's Wall in Rise of Rome, Krak des
	// Chevaliers in Middle Ages, the Art of War in Mesoamerica). Scenario
	// Civilopedias speak of the wonder's own city, but Conquests looks for the
	// wonder in any of the owner's cities (0x4c1140, 0x55a880), whatever that
	// city's size: a wonder that is itself a wall still works in a metropolis.
	public static bool DoublesFortifications(Player player) {
		return player.cities.Any(c => c.constructed_buildings.Any(cb =>
			cb.building.HasWonderFlag(SaveBuilding.WonderFlag.DoubleCityDefenses) && cb.building.IsActiveFor(player)));
	}

	// "Doubles Happiness Of" (the Oracle, for temples): whether one of the
	// player's wonders doubles the happy effect of `building`.
	public static bool DoublesHappinessOf(Player player, Building building) {
		return player.OwnsBuilding(b => b.greatWonderProperties?.buildingWithDoubledHappiness == building);
	}

	// "+1 in Each Trade-Producing Tile" (the Colossus): "increases the
	// commerce of each of the city's squares by one, if the square produced
	// at least one by itself" (Civilopedia). Only in the wonder's city.
	public static bool IncreasesTileTrade(City city, Government government = null) {
		return city.constructed_buildings.Any(cb => cb.building.IsActiveFor(city.owner, government)
			&& cb.building.HasWonderFlag(SaveBuilding.WonderFlag.IncreasedTradeInTilesProducingCommerce));
	}

	// "Pays Maintenance for All Trade Installations" (Smith's Trading
	// Company): no upkeep for harbors, marketplaces, banks, airports,
	// commercial docks and stock exchanges (Civilopedia), the buildings with
	// the commercial characteristic.
	public static bool PaysMaintenanceOf(Player player, Building building) => PaysMaintenanceOf(player, building, player.government);

	internal static bool PaysMaintenanceOf(Player player, Building building, Government government) {
		return building.greatWonderProperties == null && !building.isSmallWonder
			&& building.ToSaveBuilding().traits.Contains(Civilization.Trait.Commercial)
			&& player.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.PaysTradeMaintenance), government);
	}

	// "City Growth causes +2 citizens" (Longevity): "in all cities, when the
	// food box fills, the population grows by two instead of one"
	// (Civilopedia).
	public static int CitizensPerGrowth(Player player) {
		return Has(player, SaveBuilding.WonderFlag.CityGrowthPlusTwoCitizens) ? 2 : 1;
	}

	// "Tourist Attraction": a wonder that has "stood the test of time" adds
	// commerce to its city, the more the older it is. The Civilopedia's table
	// counts years; the editor help counts turns (2 gold after 100 turns, 4
	// after 200...). We follow the Civilopedia, which is what Civ3 shows the
	// player. An obsolete wonder still draws tourists (our reading).
	public static int TouristCommerce(City city) {
		int result = 0;
		foreach (CityBuilding cb in city.constructed_buildings) {
			if (cb.building.HasWonderFlag(SaveBuilding.WonderFlag.TouristAttraction)) {
				result += TouristCommerceForAge(cb.AgeInYears());
			}
		}
		return result;
	}

	public static int TouristCommerceForAge(int years) {
		return years switch {
			< 1000 => 0,
			<= 1500 => 2,
			<= 1750 => 4,
			<= 1875 => 6,
			<= 2000 => 8,
			<= 2250 => 10,
			<= 2500 => 12,
			_ => 14,
		};
	}

	// "Gain Any Advances Owned by 2 Civs" (the Great Library): "the owner
	// gains any advances that are known by two or more civilizations that the
	// owner has contact with" (editor). Run at the start of each turn. Only
	// advances the owner could research (prerequisites known, era reached),
	// so a chain comes one step at a time, several in a turn if need be.
	public static void GreatLibrary(GameData gameData, Player player) {
		if (player.isBarbarians || player.defeated || !Has(player, SaveBuilding.WonderFlag.GainAnyTechKnownByTwoCivs)) {
			return;
		}
		List<Player> contacts = gameData.players
			.Where(p => p != player && !p.isBarbarians && !p.defeated && player.playerRelationships.ContainsKey(p.id))
			.ToList();
		Tile where = player.cities
			.FirstOrDefault(c => c.constructed_buildings.Any(cb => cb.building.HasWonderFlag(SaveBuilding.WonderFlag.GainAnyTechKnownByTwoCivs)))?.location;
		while (true) {
			Tech tech = player.GetAvailableTechsToResearch(gameData.techs)
				.FirstOrDefault(t => contacts.Count(p => p.knownTechs.Contains(t.id)) >= 2);
			if (tech == null) {
				return;
			}
			player.AcquireTechs(gameData, [tech]);
			log.Information($"The Great Library gives {player} {tech.Name}");
			new MsgShowTemporaryPopup(player.id, Translation.TrFormat("The Great Library gives us {0}.", Translation.Tr(tech.Name)), where).send();
		}
	}

	// "+2 Free Advances" (Theory of Evolution): "two free, randomly selected
	// advances are granted" (editor), when the wonder is completed.
	public static void OnWonderBuilt(GameData gameData, City city, Building wonder) {
		if (!wonder.HasWonderFlag(SaveBuilding.WonderFlag.TwoFreeAdvances)) {
			return;
		}
		Player player = city.owner;
		for (int i = 0; i < 2; i++) {
			List<Tech> available = player.GetAvailableTechsToResearch(gameData.techs);
			if (available.Count == 0) {
				return;
			}
			Tech tech = available[GameData.rng.Next(available.Count)];
			player.AcquireTechs(gameData, [tech]);
			log.Information($"{wonder.name} gives {player} {tech.Name}");
			new MsgShowTemporaryPopup(player.id, Translation.TrFormat("{0} gives us {1}.", Translation.Tr(wonder.name), Translation.Tr(tech.Name)), city.location).send();
		}
	}

	// Conquests 0x4be7c0. A missing resource holds a finished unit
	// until the next city turn with a supply.
	public static void ProduceUnits(GameData gameData, City city, HashSet<Resource> resources = null) {
		foreach (CityBuilding cb in city.constructed_buildings.ToList()) {
			Building building = cb.building;
			if (building.unitProduced == null || building.unitFrequency <= 0 || !city.IsBuildingActive(building)) {
				continue;
			}
			int turns = city.unitProductionTurns.GetValueOrDefault(building);
			if (turns < building.unitFrequency - 1) {
				city.unitProductionTurns[building] = turns + 1;
				continue;
			}
			resources ??= city.GetAccessibleResources(gameData);
			if (!building.requiredResources.All(resources.Contains)) {
				continue;
			}
			city.unitProductionTurns[building] = 0;
			city.AddUnit(building.unitProduced, gameData);
			log.Information($"{building.name} in {city.name} produces {building.unitProduced.name}");
			new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("{0} built {1}.", city.name, Translation.Tr(building.unitProduced.name)), city.location).send();
		}
	}
}
