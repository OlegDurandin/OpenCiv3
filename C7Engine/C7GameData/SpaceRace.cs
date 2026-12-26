using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Civ3's space race (manual pp. 173-174, Civilopedia GCON_Spaceship and
// GCON_Victory).
//
// A civilization that has completed the Apollo Program may build the ten
// spaceship parts, each once and in any order, as long as the game allows a
// space race victory. "The delivery of parts to your assembly and launch
// facility is handled automatically": a finished part belongs to the
// civilization rather than to the city that built it, so losing that city
// loses nothing. When all the parts are in place the ship is launched and
// "the civilization that wins the race to launch wins the game".
//
// "Each civilization can build only one [spaceship] at a time. You can
// construct a second spaceship only if your current one is destroyed - that
// is, if your capital city is captured while your ship is under
// construction (the conquerors destroy it on the launch pad)." We take a
// razed capital to destroy it too.
public static class SpaceRace {
	private static readonly ILogger log = Log.ForContext(typeof(SpaceRace));

	public static bool Enabled(GameData gameData) => gameData?.victoryConditions is { AllowSpaceRaceVictory: true };

	internal static int Required(Rules rules, int index) {
		if (index < 0)
			return 0;
		int[] counts = rules?.SpaceshipPartRequirements;
		if (counts == null)
			return 1;
		return index < counts.Length ? Math.Max(0, counts[index]) : 0;
	}

	public static int Required(Rules rules, Building part) => Required(rules, part.spaceshipPart ?? -1);

	public static List<Building> Parts(GameData gameData) {
		return gameData.Buildings.Where(b => Required(gameData.rules, b) > 0)
			.OrderBy(b => b.spaceshipPart).ToList();
	}

	public static int PartsNeeded(GameData gameData) =>
		Parts(gameData).Sum(p => Required(gameData.rules, p));

	// Older saves can still have a physical component in the city.
	public static int Built(Player player, Building part) {
		int delivered = player.spaceshipParts.Count(name => name == part.name);
		if (delivered == 0 && player.OwnsBuilding(part))
			delivered = 1;
		return Math.Min(delivered, Required(player.rules, part));
	}

	public static bool HasPart(Player player, Building part) =>
		Built(player, part) >= Required(player.rules, part);

	internal static bool CanStartPart(Player player, Building part, City except = null) {
		int remaining = Required(player.rules, part) - Built(player, part);
		return remaining > 0 && player.cities.Count(c => c != except && c.itemBeingProduced == part) < remaining;
	}

	public static int PartsBuilt(Player player, GameData gameData) =>
		Parts(gameData).Sum(p => Built(player, p));

	public static bool IsComplete(Player player, GameData gameData) {
		List<Building> parts = Parts(gameData);
		return parts.Count > 0 && parts.All(p => HasPart(player, p));
	}

	// A city finished a part: it goes to the launch pad, and the ship lifts
	// off as soon as it is complete.
	public static void OnPartBuilt(GameData gameData, City city, Building part) {
		Player owner = city.owner;
		int built = Built(owner, part);
		if (!Enabled(gameData) || built >= Required(gameData.rules, part))
			return;
		// Include a legacy city component when delivering the next copy.
		if (built > 0 && !owner.spaceshipParts.Contains(part.name))
			owner.spaceshipParts.Add(part.name);
		owner.spaceshipParts.Add(part.name);
		log.Information($"{owner} built the spaceship part {part.name} in {city.name}");
		new MsgSpaceshipPartBuilt(owner, city, part).send();

		if (IsComplete(owner, gameData)) {
			log.Information($"{owner} launched its spaceship");
			TurnHandling.CheckVictory(gameData);
		}
	}

	// The capital of `victim` was captured or razed by `conqueror`: the ship
	// on its launch pad, if any, is destroyed.
	public static void OnCapitalLost(GameData gameData, Player victim, Player conqueror) {
		List<Building> parts = Parts(gameData);
		if (!parts.Any(p => Built(victim, p) > 0)) {
			return;
		}
		victim.spaceshipParts.Clear();
		foreach (City city in victim.cities) {
			city.constructed_buildings
				.Where(cb => cb.building.spaceshipPart != null)
				.ToList()
				.ForEach(cb => city.RemoveBuilding(cb));
		}
		log.Information($"{conqueror} destroyed the spaceship of {victim}");
		new MsgSpaceshipDestroyed(victim, conqueror).send();
	}
}
