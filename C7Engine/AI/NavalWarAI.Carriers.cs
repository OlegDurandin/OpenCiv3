using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	internal static async Task<bool> MoveCarrier(Player player, MapUnit carrier) {
		await new NavalWarAI(player, new()).DeployCarrier(carrier);
		if (carrier.hitPointsRemaining <= 0) return false;
		carrier.SkipTurn();
		return true;
	}

	private async Task DeployCarrier(MapUnit carrier) {
		Assign(carrier);
		if (carrier.location.cityAtTile?.owner == player && targets.Count > 0) {
			PrepareAirWing(carrier);
		}
		// A deck that lost its entire strike wing need not sail all the
		// way home when a land-based replacement can reach it.
		if (carrier.location.IsWater() && targets.Count > 0)
			ReinforceAtSea(carrier);
		var bombers = carrier.location.unitsOnTile.Where(u => u.IsLoadedIn(carrier)
			&& ModernizationAI.Bomber(u.unitType)).ToList();
		if (bombers.Count > 0 && StrikeRoute(carrier, bombers.Min(u => u.unitType.operationalRange)) is TilePath route) {
			await SailGroup([(carrier, route)]);
			return;
		}

		// If there is no accessible front, recover the wing in port. Rebase
		// consumes a mission, so aircraft just flown aboard must wait a turn.
		if (Route(carrier, ports.ToHashSet()) is TilePath home) {
			await Sail(carrier, home);
		}
		// During a temporary route closure keep the bombers ready rather
		// than spending every turn alternating between deck and city.
		if (carrier.location.cityAtTile?.owner == player && (targets.Count == 0 || bombers.Count == 0)) {
			foreach (var plane in carrier.location.unitsOnTile.Where(u => u.IsLoadedIn(carrier)
				&& !assigned.Contains(u) && u.CanRebaseTo(carrier.location)).ToList()) {
				Assign(plane);
				plane.Rebase(carrier.location);
			}
		}
	}

	private void ReinforceAtSea(MapUnit carrier) {
		Tile deck = carrier.location;
		if (deck.unitsOnTile.FirstOrDefault(u => u.owner == player && u.unitType.canCarryAircraft && !u.IsFull()) != carrier)
			return;
		bool Aboard(System.Func<UnitPrototype, bool> role) =>
			deck.unitsOnTile.Any(u => u.IsLoadedIn(carrier) && role(u.unitType));
		var available = player.units.Where(u => !assigned.Contains(u) && !u.IsLoaded()
			&& u.location.IsLand() && u.CanRebaseTo(deck)).OrderBy(u => u.location.DistanceTo(deck)).ToList();
		void Transfer(MapUnit plane) {
			if (plane == null) return;
			Assign(plane);
			plane.Rebase(deck);
		}
		if (!Aboard(ModernizationAI.Bomber)) {
			Transfer(available.FirstOrDefault(u => ModernizationAI.Bomber(u.unitType)
				&& !targets.Any(t => player.tileKnowledge.isActiveTile(t) && u.CanBombTile(t))));
		}
		if (!carrier.IsFull() && Aboard(ModernizationAI.Bomber) && !Aboard(ModernizationAI.Fighter)) {
			Transfer(available.FirstOrDefault(u => ModernizationAI.Fighter(u.unitType)
				&& u.location.unitsOnTile.Any(v => v != u && v.owner == player && !v.IsLoaded()
					&& ModernizationAI.Fighter(v.unitType) && (v.CanFlyMission() || v.onAirSuperiority))));
		}
	}

	private void PrepareAirWing(MapUnit carrier) {
		Tile port = carrier.location;
		// Rebase selects the first available deck in a stack.
		if (port.unitsOnTile.FirstOrDefault(u => u.owner == player && u.unitType.canCarryAircraft && !u.IsFull()) != carrier)
			return;

		bool Available(MapUnit plane) => plane.owner == player && !plane.IsLoaded() && !assigned.Contains(plane)
			&& plane.CanRebaseTo(port);
		void Transfer(MapUnit plane) {
			Assign(plane);
			plane.Rebase(port);
		}

		var bombers = port.unitsOnTile.Where(u => ModernizationAI.Bomber(u.unitType) && Available(u)).ToList();
		if (!port.unitsOnTile.Any(u => u.IsLoadedIn(carrier) && ModernizationAI.Bomber(u.unitType))) {
			if (bombers.Count == 0) {
				// From another base, the first flight brings the bomber to
				// the city. Boarding the ship is a separate mission next turn.
				var inbound = player.units.Where(u => ModernizationAI.Bomber(u.unitType) && Available(u))
					.OrderBy(u => u.location.DistanceTo(port)).FirstOrDefault();
				if (inbound != null) Transfer(inbound);
				return;
			}
			Transfer(bombers[0]);
			bombers.RemoveAt(0);
		}
		// Never take the last interceptor defending the port.
		if (!carrier.IsFull() && !port.unitsOnTile.Any(u => u.IsLoadedIn(carrier) && ModernizationAI.Fighter(u.unitType))) {
			var spare = port.unitsOnTile.Where(u => ModernizationAI.Fighter(u.unitType) && Available(u)).Skip(1).FirstOrDefault();
			if (spare != null) Transfer(spare);
		}
		foreach (var bomber in bombers.Take(carrier.FreeCapacity())) Transfer(bomber);
	}

	private TilePath StrikeRoute(MapUnit carrier, int reach) {
		HashSet<Tile> stations = new();
		HashSet<Tile> priority = new();
		foreach (Tile city in targets) {
			// A charted city still needs a spotter. Close to radar range if
			// the invasion force cannot already see the target.
			int range = player.tileKnowledge.isActiveTile(city) ? reach :
				System.Math.Min(reach, carrier.unitType.hasRadar ? EngineStorage.gameData.rules.RadarTileVisibility : 1);
			bool support = city.cityAtTile.id == player.campaign?.Objective || landings.Any(l => l.objective == city);
			foreach (Tile sea in city.GetTilesWithinTileSquare(range)) {
				if (!Tile.IsTileValid(sea) || !sea.IsWater() || !player.tileKnowledge.isTileKnown(sea)
					|| sea.DistanceTo(city) < System.Math.Min(2, range) || sea.DistanceTo(city) > range)
					continue;
				stations.Add(sea);
				if (support) priority.Add(sea);
			}
		}
		return (priority.Count < stations.Count ? Route(carrier, priority) : null) ?? Route(carrier, stations);
	}
}
