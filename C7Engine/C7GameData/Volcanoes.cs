using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Volcanic eruptions. What Civ3 does:
//
// - Each volcano erupts at least once within the editor's eruption period,
//   5000 years in Conquests (editor help, Disasters page). The chance goes by
//   years, not turns, so volcanoes are livelier in the early, long turns
//   (players, CivFanatics thread 96133).
// - Usually the game first says the volcano is now active, and it erupts a
//   turn or a few later (Civilopedia: a black cloud of smoke may show some
//   turns before; players, CivFanatics 96133 and 330741).
// - The lava runs over some of the eight squares around the volcano, from one
//   to all of them (CivFanatics 330741). Units there burn, a city there is
//   destroyed, improvements are wiped out, a citizen working the square dies,
//   and the square is left polluted until a worker clears the damage
//   (Civilopedia: lava looks like pollution; players, CivFanatics 96133,
//   108299, 330741). The game strings say "Volcano has erupted!", "Our units
//   were burned to a crisp by a lava flow!", "$CITY0 is torched by the
//   volcanic eruption!".
// - Lava does not flow into the sea (players, CivFanatics 330741).
//
// Ours: a volcano becomes active with a chance of the turn's years over the
// eruption period and erupts one to three turns later; each neighbouring
// land square is hit one time in two, and at least one is.
public static class Volcanoes {
	public const int MaxWarningTurns = 3;
	public const int LavaChancePercent = 50;

	// A volcano that is about to erupt.
	public class ActiveVolcano {
		public int x;
		public int y;
		public int eruptsOnTurn;
	}

	public static void DoTurn(GameData gameData, Random random) {
		foreach (ActiveVolcano active in gameData.activeVolcanoes.Where(a => a.eruptsOnTurn <= gameData.turn).ToList()) {
			gameData.activeVolcanoes.Remove(active);
			Tile volcano = gameData.map.tileAt(active.x, active.y);
			if (Tile.IsTileValid(volcano) && volcano.IsVolcano()) {
				Erupt(gameData, volcano, random);
			}
		}

		int period = gameData.rules.EruptionPeriod;
		if (period <= 0) {
			return;
		}
		// The chance is the turn's years over the period; counted in
		// thousandths so that short turns still have one.
		double years = gameData.timeOptions?.YearsInTurn(gameData.turn) ?? 1;
		int odds = (int)Math.Ceiling(years * 1000);
		foreach (Tile volcano in gameData.map.tiles.Where(t => t.IsVolcano()).ToList()) {
			if (IsActive(gameData, volcano) || random.Next(period * 1000) >= odds) {
				continue;
			}
			gameData.activeVolcanoes.Add(new ActiveVolcano {
				x = volcano.XCoordinate,
				y = volcano.YCoordinate,
				eruptsOnTurn = gameData.turn + 1 + random.Next(MaxWarningTurns),
			});
			TellThoseWhoKnow(gameData, volcano, Tr("A volcano is now active!"));
		}
	}

	public static bool IsActive(GameData gameData, Tile volcano) {
		return gameData.activeVolcanoes.Any(a => a.x == volcano.XCoordinate && a.y == volcano.YCoordinate);
	}

	// The squares the lava may run over.
	public static List<Tile> Slopes(Tile volcano) {
		return volcano.GetTilesWithinRankDistance(1)
			.Where(t => t != volcano && Tile.IsTileValid(t) && t.IsLand())
			.ToList();
	}

	public static List<Tile> Erupt(GameData gameData, Tile volcano, Random random) {
		List<Tile> slopes = Slopes(volcano);
		List<Tile> hit = slopes.Where(_ => random.Next(100) < LavaChancePercent).ToList();
		if (hit.Count == 0 && slopes.Count > 0) {
			hit.Add(slopes[random.Next(slopes.Count)]);
		}

		volcano.Animate(AnimatedEffect.Eruption);
		TellThoseWhoKnow(gameData, volcano, Tr("The volcano has erupted!"));

		HashSet<Player> burned = [];
		foreach (Tile tile in hit) {
			foreach (MapUnit unit in tile.unitsOnTile.ToList()) {
				if (gameData.mapUnits.Contains(unit)) {
					burned.Add(unit.owner);
					gameData.RemoveUnit(unit);
				}
			}

			if (tile.cityAtTile is City city) {
				Player owner = city.owner;
				string name = city.name;
				CityInteractions.DestroyCity(tile);
				if (owner.isHuman) {
					new MsgShowTemporaryPopup(owner.id, TrFormat("{0} is torched by the volcanic eruption!", name), tile).send();
				}
			} else if (tile.personWorkingTile is CityResident resident) {
				resident.city.RemoveCitizen(resident);
			}

			foreach (TerrainImprovement improvement in tile.overlays.GetManMadeImprovements().ToList()) {
				tile.overlays.Remove(improvement);
			}
			tile.Pollute();
			foreach (Player player in gameData.players.Where(p => p.tileKnowledge.isTileKnown(tile))) {
				player.tileKnowledge.TileSeen(tile);
			}
		}

		foreach (Player owner in burned.Where(p => p.isHuman)) {
			new MsgShowTemporaryPopup(owner.id, Tr("Our units were burned to a crisp by a lava flow!"), volcano).send();
		}
		return hit;
	}

	private static void TellThoseWhoKnow(GameData gameData, Tile volcano, string message) {
		foreach (Player player in gameData.players.Where(p => p.isHuman && p.tileKnowledge.isTileKnown(volcano))) {
			new MsgShowTemporaryPopup(player.id, message, volcano).send();
		}
	}
}
