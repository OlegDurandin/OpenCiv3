using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal static class ScenarioAI {
	// The target must be charted. The caller still checks diplomacy and
	// military feasibility before committing an army.
	internal static bool RelicObjective(Player player, Tile tile) =>
		EngineStorage.gameData.victoryConditions?.ReverseCaptureTheFlag == true
		&& player.tileKnowledge.isTileKnown(tile) && VictoryPoints.IsLocation(tile)
		&& player.units.Any(u => u.flagOrigin != null && !u.unitType.isFlag);

	// Only reward occupation when the scenario actually pays for it. A
	// marked tile can instead be a delivery point with no per-turn income.
	internal static bool ScoresForHolding(Tile tile) =>
		VictoryPoints.On(EngineStorage.gameData) && EngineStorage.gameData.rules.VictoryLocationPoints > 0
		&& VictoryPoints.IsLocation(tile);

	internal static bool ProducesTreasure(Building building) =>
		building.unitProduced?.isFlag == true && building.unitFrequency > 0;

	internal static int BuildingBonus(GameData game, City city, Building building) {
		if (city.owner.isHuman) return 0;
		if (building.doublesSacrifice && city.owner.units.Any(u => EligibleCaptive(u)
				&& u.location.continent == city.location.continent)) return 30;
		if (!ProducesTreasure(building) || !ScenarioFlags.Enabled(game) || !game.rules.CaptureAnyFlag) return 0;
		int remaining = game.timeOptions.turnLimit - game.turn;
		int construction = city.TurnsToProduce(building);
		if (construction >= remaining) return 0;
		int shipments = (remaining - construction) / building.unitFrequency;
		return shipments == 0 ? 0 : 55 + 10 * Math.Min(shipments, 5);
	}

	private static bool EligibleCaptive(MapUnit u) =>
		u.unitType.actions.Contains(UnitAction.Sacrifice) && u.IsCaptive() && !u.IsLoaded()
		&& u.WorkerJob == null && u.hitPointsRemaining > 0 && u.movementPoints.canMove;

	// Keep a workforce. Only spare captives can be diverted from improvements.
	internal static async Task UseCaptives(Player player, HashSet<MapUnit> assigned) {
		if (player.isHuman || player.isBarbarians || player.cities.Count == 0
				|| !player.KnowsAdvance(t => t.PermitsSacrifice)) return;
		int workers = player.units.Count(u => u.unitType.isWorker);
		foreach (var captive in player.units.Where(u => !assigned.Contains(u) && EligibleCaptive(u)).ToList()) {
			if (captive.unitType.isWorker && workers <= player.cities.Count) continue;
			var here = captive.location;
			var cities = player.cities.Where(c => c.location.continent == here.continent && !c.isInCivilDisorder
					&& c.ResisterCount() == 0 && here.DistanceTo(c.location) <= 8)
				.OrderBy(c => here.DistanceTo(c.location) - (c.ActiveBuildings().Any(b => b.doublesSacrifice) ? 4 : 0));
			foreach (var city in cities) {
				if (here != city.location) {
					var path = PathingAlgorithmChooser.GetAlgorithm(captive).PathFrom(here, city.location, captive);
					if (path?.PathLength() is not > 0 || path.path.Any(t => !player.HasExploredTile(t)
							|| t.OwningPlayer() is Player owner && owner != player || !captive.CanEnterPeacefully(t))) continue;
					PlayerAI.AssignForTurn(captive, assigned);
					captive.Wake();
					await LandWarAI.March(captive, path);
				}
				if (captive.location == city.location) {
					bool used = Sacrifice.Execute(captive, city, Sacrifice.Culture(captive));
					if (used && captive.unitType.isWorker) workers--;
				}
				break;
			}
		}
	}

	private static bool CanFetch(MapUnit unit, Tile tile) {
		if (!unit.CanDefendOnLand() || unit.IsLoaded() || unit.flagOrigin != null || unit.unitType.isFlag)
			return false;
		if (unit.location == tile) return true;
		if (unit.location.continent != tile.continent || unit.location.DistanceTo(tile) > 10
				|| !unit.movementPoints.canMove || !LandWarAI.CanMobilize(unit)) return false;
		// Never pull the only defender out of a different town.
		return !unit.location.HasCity() || unit.location.unitsOnTile.Any(other => other != unit
			&& other.owner == unit.owner && !other.IsLoaded() && other.CanDefendOnLand() && other.flagOrigin == null);
	}

	// A flag can be produced in an empty town, or dropped when its escort dies.
	internal static async Task CollectFlags(Player player, GameData game, HashSet<MapUnit> assigned) {
		if (player.isHuman || player.isBarbarians || !ScenarioFlags.Enabled(game)) return;
		foreach (var flag in player.units.Where(u => ScenarioFlags.CanPickUp(game, u, player)).ToList()) {
			if (!player.units.Contains(flag)) continue;
			var tile = flag.location;
			var guards = player.units.Where(u => !assigned.Contains(u) && CanFetch(u, tile))
				.OrderBy(u => u.location.DistanceTo(tile));
			foreach (var guard in guards) {
				if (guard.location == tile) {
					ScenarioFlags.Visit(game, guard);
					break;
				}
				var route = PathingAlgorithmChooser.GetAlgorithm(guard).PathFrom(guard.location, tile, guard);
				if (route?.PathLength() is not > 0 || route.path.Any(t => !guard.CanEnterPeacefully(t))) continue;
				PlayerAI.AssignForTurn(guard, assigned);
				guard.Wake();
				await LandWarAI.March(guard, route);
				break;
			}
		}
	}
}
