using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine.Pathing;
using C7GameData;

namespace C7Engine.AI;

internal sealed partial class NavalWarAI {
	// Hull and wing can be built in parallel. Do not count the port's own
	// order, which would be displaced by the carrier.
	internal static int CarrierReach(City port) {
		bool CanJoin(UnitPrototype type, Tile from) => ModernizationAI.Bomber(type)
			&& type.actions.Contains(UnitAction.Rebase)
			&& from.DistanceTo(port.location) <= MapUnit.RebaseRangeFactor * type.operationalRange;
		var ready = port.owner.units.Where(u => !u.IsLoaded() && CanJoin(u.unitType, u.location))
			.Select(u => u.unitType.operationalRange);
		var inbound = port.owner.cities.Where(c => c != port && c.itemBeingProduced is UnitPrototype u
			&& CanJoin(u, c.location) && c.TurnsUntilProductionFinished() <= 15)
			.Select(c => ((UnitPrototype)c.itemBeingProduced).operationalRange);
		return ready.Concat(inbound).DefaultIfEmpty().Max();
	}

	internal static void ExpediteCarrier(Player player, GameData game) {
		if (player.isHuman || player.government?.hurryingType != Government.HurryProductionType.PaidLabor)
			return;
		foreach (var port in player.cities) {
			if (port.itemBeingProduced is not UnitPrototype { canCarryAircraft: true } hull
				|| port.shieldsStored <= 0 || port.TurnsUntilProductionFinished() <= 1
				|| !ChooseProducible.WantsCarrier(player, port, PlayerRelationship.IsInAnyWar(player, game.players))
				|| !hull.CanProduce(port, port.GetAccessibleResources(game)) || !CanDeployCarrier(port, hull)) continue;
			// Keep the army reserve and cover ten turns of any deficit.
			long surplus = DomesticAI.SpendableGold(player, game) + 10L * System.Math.Min(0, player.CalculateGoldPerTurn());
			int cost = port.GetHurryProductionDetails().goldCost;
			if (cost > 0 && cost <= surplus / 2) port.HurryProduction();
		}
	}

	internal static bool CanDeployCarrier(City port, UnitPrototype type) {
		int reach = CarrierReach(port);
		if (reach == 0 || type.immobile || type.capacity < 1) return false;
		var fleet = new NavalWarAI(port.owner, new());
		fleet.targets.RemoveAll(t => port.owner.cities.Any(c => c.location.DistanceTo(t) <= reach));
		var ship = type.GetInstance(ID.None(type.name), type, port.owner, location: port.location);
		return fleet.StrikeRoute(ship, reach) != null;
	}

	internal static async Task<bool> MoveCarrier(Player player, MapUnit carrier) {
		await new NavalWarAI(player, new()).DeployCarrier(carrier);
		if (carrier.hitPointsRemaining <= 0) return false;
		carrier.SkipTurn();
		return true;
	}

	// Rebasing to a port and boarding a ship consume separate missions.
	// Bring the wing in on the last construction turn so it can sail at once.
	private async Task StageCarrierGroup(City port) {
		var hull = (UnitPrototype)port.itemBeingProduced;
		if (!hull.CanProduce(port, port.GetAccessibleResources(EngineStorage.gameData)) || !CanDeployCarrier(port, hull))
			return;
		Tile dock = port.location;
		bool Available(MapUnit u) => !u.IsLoaded() && !assigned.Contains(u) && u.location.IsLand()
			&& u.CanRebaseTo(dock);
		void Bring(MapUnit plane) {
			Assign(plane);
			plane.Rebase(dock);
		}
		if (!dock.unitsOnTile.Any(u => u.owner == player && !u.IsLoaded() && ModernizationAI.Bomber(u.unitType))) {
			var bomber = player.units.Where(u => ModernizationAI.Bomber(u.unitType) && Available(u)
				&& !targets.Any(t => player.tileKnowledge.isActiveTile(t) && u.CanBombTile(t)))
				.MinBy(u => u.location.DistanceTo(dock));
			if (bomber == null) return;
			Bring(bomber);
		}
		// PrepareAirWing retains the first interceptor in port. Only transfer
		// a spare from a base that will retain its own air cover as well.
		if (hull.capacity > 1 && dock.unitsOnTile.Count(u => u.owner == player && !u.IsLoaded()
				&& ModernizationAI.Fighter(u.unitType)) == 1) {
			var fighter = player.units.Where(u => Available(u) && SpareFighter(u)).MinBy(u => u.location.DistanceTo(dock));
			if (fighter != null) Bring(fighter);
		}
		var escort = FindEscort(player.units.Where(u => Warship(u.unitType)), dock, immediate: true);
		if (escort.ship != null) await Sail(escort.ship, escort.route);
	}

	private bool SpareFighter(MapUnit plane) => ModernizationAI.Fighter(plane.unitType)
		&& plane.location.unitsOnTile.Any(v => v != plane && v.owner == player && !v.IsLoaded()
			&& ModernizationAI.Fighter(v.unitType) && (v.CanFlyMission() || v.onAirSuperiority));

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
			Transfer(available.FirstOrDefault(SpareFighter));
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
