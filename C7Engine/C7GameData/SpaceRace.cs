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

	// The parts a ship is made of: every building that is a spaceship part.
	public static List<Building> Parts(GameData gameData) {
		return gameData.Buildings.Where(b => b.spaceshipPart != null).OrderBy(b => b.spaceshipPart).ToList();
	}

	// Saves from before parts were delivered to the launch pad kept them as
	// buildings of the city that built them; those count too.
	public static bool HasPart(Player player, Building part) {
		return player.spaceshipParts.Contains(part.name) || player.OwnsBuilding(part);
	}

	public static int PartsBuilt(Player player, GameData gameData) {
		return Parts(gameData).Count(p => HasPart(player, p));
	}

	public static bool IsComplete(Player player, GameData gameData) {
		List<Building> parts = Parts(gameData);
		return parts.Count > 0 && parts.All(p => HasPart(player, p));
	}

	// A city finished a part: it goes to the launch pad, and the ship lifts
	// off as soon as it is complete.
	public static void OnPartBuilt(GameData gameData, City city, Building part) {
		Player owner = city.owner;
		if (!owner.spaceshipParts.Contains(part.name)) {
			owner.spaceshipParts.Add(part.name);
		}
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
		if (!parts.Any(p => HasPart(victim, p))) {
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
