using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;
using static C7Engine.Translation;

namespace C7GameData;

// What rioters do in a city left in disorder. What Civ3 does:
//
// - Prolonged disorder may destroy improvements and disrupt the current
//   project, and may in the end overthrow the government (Civilopedia
//   GCON_Disorder; script.txt CIVIL_DISORDER_INTENSIFIES and REVOLUTION).
// - The editor's "Chance of Rioting" (20%) is the chance of rioting in a city
//   that is in disorder.
//
// Ours: as with a meltdown, never on the turn disorder begins; each riot
// destroys one thing at random, an improvement (no wonder, palace or spaceship
// part) or the shields of the current project. The original doesn't say when
// the government falls: here a riot topples it once more than half of the
// cities, and at least three, have been in disorder that long.
public static class Riots {
	private static readonly ILogger log = Log.ForContext(typeof(Riots));
	private const int CITIES_TO_OVERTHROW = 3;

	public static bool CanRiot(City city) => city.turnsInCivilDisorder >= 2;

	public static void DoTurn(GameData gameData, Random random) {
		foreach (Player player in gameData.players.Where(p => !p.isBarbarians && !p.defeated).ToList()) {
			bool rioted = false;
			foreach (City city in player.cities.Where(CanRiot).ToList()) {
				if (random.Next(100) < gameData.rules.RiotChancePercent) {
					rioted = true;
					Rampage(city, random);
				}
			}
			if (rioted && WouldOverthrow(player)) {
				Overthrow(gameData, player);
			}
		}
	}

	public static bool WouldOverthrow(Player player) {
		int rioting = player.cities.Count(CanRiot);
		return rioting >= CITIES_TO_OVERTHROW && rioting * 2 > player.cities.Count;
	}

	private static void Rampage(City city, Random random) {
		List<CityBuilding> targets = city.constructed_buildings.Where(cb => !cb.building.isCenterOfEmpire
			&& !cb.building.IsGreatWonder() && !cb.building.isSmallWonder && cb.building.spaceshipPart == null).ToList();
		bool project = city.shieldsStored > 0;
		if (targets.Count == 0 && !project) {
			return;
		}
		int pick = random.Next(targets.Count + (project ? 1 : 0));
		string message;
		if (pick < targets.Count) {
			city.RemoveBuilding(targets[pick]);
			message = TrFormat("The disorder in {0} is getting worse! {1} lies in ruins!", city.name, Tr(targets[pick].building.name));
		} else {
			city.SetStoredShields(0);
			message = TrFormat("The disorder in {0} is getting worse! All work on {1} has been destroyed!", city.name, Tr(city.itemBeingProduced.name));
		}
		log.Information("Riot in {City}: {Message}", city, message);
		if (city.owner.isHuman) {
			new MsgShowTemporaryPopup(city.owner.id, message, city.location).send();
		}
	}

	private static void Overthrow(GameData gameData, Player player) {
		string fallen = player.government?.name;
		if (!player.BeginRevolution(gameData, overthrown: true)) {
			return;
		}
		log.Information("{Player}'s government fell to riots", player);
		if (player.isHuman) {
			new MsgShowTemporaryPopup(player.id, TrFormat("The people have overthrown our government ({0}). The country is in anarchy!", Tr(fallen)),
				player.cities[0].location).send();
		}
	}
}
