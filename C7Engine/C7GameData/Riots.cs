using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Serilog;
using static C7Engine.Translation;

namespace C7GameData;

// What rioters do in a city left in disorder, as in Conquests (0x4be080):
//
// - From the second turn of disorder a city riots with the editor's "Chance
//   of Rioting" (20%). A town, up to the first size limit, must then also roll
//   under twice that chance. The capital never riots.
// - Rioters look for a random kind of building, 21 times and once more for
//   each citizen. They destroy the first one that the city has and that isn't
//   a palace, a wonder, or an aqueduct or hospital that lets the city grow.
//   Towns with few buildings often get away with it.
// - Every turn the player hears of each of their cities in disorder: of the
//   building that burnt, or else just of the disorder.
//
// The Civilopedia also warns of a ruined project and an overthrown government,
// but the program does neither. Governments fall to war weariness alone, see
// WarWeariness.
public static class Riots {
	private static readonly ILogger log = Log.ForContext(typeof(Riots));
	private const int SEARCHES = 21;

	public static bool CanRiot(City city) => city.turnsInCivilDisorder >= 2 && !city.IsCapital();

	public static void DoTurn(GameData gameData, Random random) {
		foreach (Player player in gameData.players.Where(p => !p.isBarbarians && !p.defeated).ToList()) {
			foreach (City city in player.cities.Where(c => c.turnsInCivilDisorder > 0).ToList()) {
				string message = CanRiot(city) && Breaks(city, gameData.rules, random)
					? Rampage(city, gameData.Buildings, random) : null;
				if (player.isHuman) {
					// Civ3's CIVIL_DISORDER_INTENSIFIES and CIVIL_DISORDER.
					message ??= TrFormat("Civil disorder in {0}!", city.name);
					new MsgShowTemporaryPopup(player.id, message, city.location).send();
				}
			}
		}
	}

	private static bool Breaks(City city, Rules rules, Random random) =>
		random.Next(100) < rules.RiotChancePercent
		&& (city.residents.Count > rules.MaximumLevel1CitySize || random.Next(100) < 2 * rules.RiotChancePercent);

	private static bool Safe(Building building) => building.isCenterOfEmpire || building.IsGreatWonder()
		|| building.isSmallWonder || building.allowsCitySize2 || building.allowsCitySize3;

	// Returns what to tell the owner, or null if nothing burnt.
	private static string Rampage(City city, List<Building> kinds, Random random) {
		for (int i = city.residents.Count + SEARCHES; i > 0 && kinds.Count > 0; i--) {
			Building kind = kinds[random.Next(kinds.Count)];
			CityBuilding target = city.constructed_buildings.Find(cb => cb.building == kind);
			if (target == null || Safe(kind)) {
				continue;
			}
			city.RemoveBuilding(target);
			string message = TrFormat("The disorder in {0} is getting worse! {1} lies in ruins!", city.name, Tr(kind.name));
			log.Information("Riot in {City}: {Message}", city, message);
			return message;
		}
		return null;
	}
}
