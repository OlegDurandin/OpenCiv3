using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Disease, "a localized problem" of some terrain, unlike a plague:
//
// - Flood plains, jungle and marsh can kill citizens and the units that stay
//   there too long (Civilopedia, GCON_Disease). Which terrain does is set in
//   the editor, together with a strength that "indicates how often disease
//   will strike", 50 for all of them by default (editor help, Disease).
// - The advance the editor calls Sanitation cures the terrain so marked: in
//   the standard rules flood plains, but not jungle or marsh.
// - Citizens die if they work such a square, units if they are fortified on
//   it (most players, CivFanatics 37627, 268630, 310291).
//
// Ours: nobody has measured the chances. Players guess at one unit in a
// hundred each turn at most, and at decades between the deaths in a jungle
// city, so strength 50 kills on each square with a chance of 0.5% a turn.
public static class TropicalDisease {
	public const int StrengthDivisor = 10000;

	public static bool Threatens(Player player, Tile tile) {
		TerrainType terrain = tile.overlayTerrainType;
		return terrain.causesDisease && terrain.diseaseStrength > 0
			&& !(terrain.diseaseCuredBySanitation && player.KnowsAdvance(t => t.DisablesDiseases));
	}

	private static bool Strikes(Player player, Tile tile, Random random) =>
		Threatens(player, tile) && random.Next(StrengthDivisor) < tile.overlayTerrainType.diseaseStrength;

	// Part of the city's own turn, see CityTurn.
	public static void StrikeCity(City city, Random random) {
		if (city.residents.Count <= 1) return;
		// One death a turn is enough of an epidemic.
		CityResident victim = city.residents.FirstOrDefault(r =>
			Tile.IsTileValid(r.tileWorked) && Strikes(city.owner, r.tileWorked, random));
		if (victim == null) return;
		city.RemoveCitizen(victim);
		if (city.owner.isHuman) {
			new MsgShowTemporaryPopup(city.owner.id, TrFormat("Disease has struck {0}. A citizen has died.", city.name), city.location).send();
		}
	}

	public static void StrikeUnits(GameData gameData, Random random) {
		List<MapUnit> dead = gameData.mapUnits.Where(u => MayFallIll(u) && Strikes(u.owner, u.location, random)).ToList();
		foreach (MapUnit unit in dead) {
			Player owner = unit.owner;
			Tile location = unit.location;
			gameData.RemoveUnit(unit);
			if (owner.isHuman) {
				new MsgShowTemporaryPopup(owner.id, TrFormat("Our {0} has died of jungle fever!", Tr(unit.unitType.name)), location).send();
			}
		}
	}

	// Ours: armies and kings are spared, as kings are by the plague
	// (Civilopedia, GCON_Plague), and so is a garrison under a city's roofs.
	private static bool MayFallIll(MapUnit unit) =>
		unit.isFortified && unit.IsLandUnit() && unit.loadedOnUnitId == null && !unit.location.HasCity()
		&& !unit.owner.isBarbarians && !unit.unitType.isArmy && !unit.unitType.flags.Contains(Save.SaveUnitPrototype.Flag.King);
}
