using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// Planes of an AI (our own simple plan; Civ3's AI is unknown): fighters
	// fly air superiority over their base; bombers bomb the enemy units
	// nearest our cities, else enemy cities, in range, with smart weapons at
	// their buildings (see PrecisionTarget); a bomber with nothing
	// in reach boards a carrier in its port that will take it to the enemy
	// (see CarrierAI); a recon plane looks at the nearest enemy city it
	// doesn't see; a plane with nothing to do in reach rebases to the base
	// of ours (city, airfield or carrier) nearest the enemy.
	class AirAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<AirAI>();

		public string SummarizePlan() => "Fly missions";

		public void UpdateOnDeath() { }

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			GameData gameData = EngineStorage.gameData;
			List<Player> enemies = gameData.players.Where(p => p != player && PlayerRelationship.AtWar(player, p)).ToList();

			if (unit.HasAirMission(UnitAction.AirSuperiority)) {
				// A multirole fighter may strike while another covers its base.
				if (enemies.Count > 0 && unit.CanFlyMission() && HasCover(unit, player)
						&& PrecisionTarget(player, unit, enemies, ordinary: null) is Tile factory) {
					unit.onAirSuperiority = false;
					log.Information($"{player}'s {unit} strikes the buildings of {factory}");
					return C7GameData.UnitAI.MoveResult.MoveRequested(Bomb(unit, factory, precision: true));
				}
				if (PatrolBase(player, unit) is Tile baseTile) {
					unit.Rebase(baseTile);
					return C7GameData.UnitAI.Result.InProgress;
				}
				if (!unit.onAirSuperiority) {
					unit.StartAirSuperiority();
				} else {
					unit.movementPoints.onConsumeAll();
				}
				return C7GameData.UnitAI.Result.InProgress;
			}

			if (enemies.Count == 0 || !unit.CanFlyMission()) {
				unit.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}

			Tile target = BombingTarget(gameData, player, unit, enemies);
			if (PrecisionTarget(player, unit, enemies, target) is Tile strike) {
				log.Information($"{player}'s {unit} strikes the buildings of {strike}");
				return C7GameData.UnitAI.MoveResult.MoveRequested(Bomb(unit, strike, precision: true));
			}
			if (target != null) {
				log.Information($"{player}'s {unit} bombs {target}");
				return C7GameData.UnitAI.MoveResult.MoveRequested(Bomb(unit, target));
			}

			// Keep the strike group together while the fleet closes the distance.
			if (unit.AirBaseCarrier() != null) {
				unit.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}

			if (CarrierToBoard(player, unit) is MapUnit carrier) {
				log.Information($"{player}'s {unit} boards {carrier}");
				unit.Rebase(unit.location);
				return C7GameData.UnitAI.Result.InProgress;
			}

			Tile recon = ReconTarget(player, unit, enemies);
			if (recon != null) {
				log.Information($"{player}'s {unit} flies recon over {recon}");
				unit.Recon(recon);
				return C7GameData.UnitAI.Result.InProgress;
			}

			Tile forward = ForwardBase(gameData, player, unit, enemies);
			if (forward != null) {
				log.Information($"{player}'s {unit} rebases to {forward}");
				unit.Rebase(forward);
				return C7GameData.UnitAI.Result.InProgress;
			}

			unit.SkipTurn();
			return C7GameData.UnitAI.Result.InProgress;
		}

		// Spread out duplicate interceptors, keeping coverage over the
		// original base. Count planes that just rebased but cannot fly yet.
		internal static Tile PatrolBase(Player player, MapUnit unit) {
			if (unit.IsLoaded() || !unit.CanFlyMission() || unit.location.cityAtTile?.owner != player)
				return null;
			var others = player.units.Where(u => u != unit && u.HasAirMission(UnitAction.AirSuperiority)
				&& !u.IsLoaded()).ToList();
			bool Covered(Tile tile) => others.Any(u => u.location.DistanceTo(tile) <= u.InterceptRange());
			if (!Covered(unit.location))
				return null;
			return player.cities.Where(c => !Covered(c.location) && unit.CanRebaseTo(c.location))
				.OrderByDescending(c => ModernizationAI.AirThreat(player, c.location))
				.ThenByDescending(c => c.IsCapital())
				.ThenByDescending(c => c.CurrentProductionYield().useful)
				.Select(c => c.location).FirstOrDefault();
		}

		private static async Task<bool> Bomb(MapUnit unit, Tile target, bool precision = false) {
			await unit.Bombard(target, precision);
			return unit.hitPointsRemaining > 0;
		}

		// Only visible defenses enter the estimate. Never ask the combat
		// resolver for a hidden interceptor or inspect buildings under fog.
		internal static int AirRisk(Player player, Tile target) {
			int flak = target.unitsOnTile.Where(u => u.unitType.airDefense > 0 && u.IsVisibleTo(player)
				&& PlayerRelationship.AtWar(player, u.owner)).OrderByDescending(u => u.unitType.airDefense)
				.Take(AirDefense.MaxAntiAircraftShots).Sum(u => u.unitType.airDefense);
			if (target.cityAtTile is City city && city.ActiveBuildings().Any(b => b.airPower > 0))
				flak += 10;
			return flak;
		}

		// Keep the last interceptor at each base. A second fighter can
		// scout an already charted objective for a ready strike aircraft.
		internal static void ScoutForStrike(Player player, HashSet<MapUnit> assigned, IEnumerable<Tile> objectives) {
			var scouts = player.units.Where(u => u.HasAirMission(UnitAction.Recon) && u.CanFlyMission()
				&& !assigned.Contains(u)).OrderBy(u => ModernizationAI.Bomber(u.unitType))
				.ThenBy(u => u.unitType.operationalRange).ToList();
			if (scouts.Count == 0) return;
			foreach (Tile tile in objectives.Distinct()) {
				if (!player.tileKnowledge.isTileKnown(tile) || player.tileKnowledge.isActiveTile(tile)
					|| tile.cityAtTile is not City city || !PlayerRelationship.AtWar(player, city.owner)) continue;
				var scout = scouts.FirstOrDefault(u => u.CanReconTile(tile)
					&& (!ModernizationAI.Fighter(u.unitType) || HasCover(u, player))
					&& player.units.Any(b => b != u && !assigned.Contains(b) && ModernizationAI.Bomber(b.unitType)
						&& b.CanFlyMission() && b.InOperationalRange(tile)));
				if (scout == null) continue;
				PlayerAI.AssignForTurn(scout, assigned);
				scout.Recon(tile);
			}
		}

		private static bool HasCover(MapUnit plane, Player player) => player.units.Any(u => u != plane
			&& u.loadedOnUnitId == plane.loadedOnUnitId && u.HasAirMission(UnitAction.AirSuperiority)
			&& (u.onAirSuperiority || u.CanFlyMission()) && u.location.DistanceTo(plane.location) <= u.InterceptRange());

		// Use conventional missiles against defended positions first, then
		// short-range aircraft. Recheck defenders after every attack.
		internal static async Task SupportAssaults(Player player, HashSet<MapUnit> assigned, IEnumerable<Tile> objectives) {
			var targets = objectives.Distinct().Where(t => !t.HasCity() || PlayerRelationship.AtWar(player, t.cityAtTile.owner)).ToList();
			if (targets.Count == 0) return;
			ScoutForStrike(player, assigned, targets);
			targets.RemoveAll(t => !player.tileKnowledge.isActiveTile(t));
			if (targets.Count == 0) return;
			var strikes = player.units.Where(u => !assigned.Contains(u) && u.movementPoints.canMove
				&& (u.unitType.cruiseMissile && !u.unitType.nuclearWeapon && !u.IsLoaded()
					|| ModernizationAI.Bomber(u.unitType) && u.CanFlyMission()))
				.OrderByDescending(u => u.unitType.cruiseMissile).ThenBy(u => u.unitType.operationalRange).ToList();
			foreach (var strike in strikes) {
				bool missile = strike.unitType.cruiseMissile;
				var eligible = targets.Where(t => player.tileKnowledge.isActiveTile(t)
					&& strike.CanBombardTile(t, out var kind) && kind == MapUnit.BombardTarget.Unit)
					.Where(t => {
						var unit = t.FindTopDefenderForBombard(strike);
						return !unit.owner.isBarbarians && PlayerRelationship.AtWar(player, unit.owner) && unit.IsVisibleTo(player);
					});
				var target = missile ? eligible.Where(t => AirRisk(player, t) > 0).MaxBy(t => AirRisk(player, t))
					: eligible.MinBy(t => AirRisk(player, t));
				if (target == null) continue;
				PlayerAI.AssignForTurn(strike, assigned);
				await strike.Bombard(target);
			}
		}

		public static Tile BombingTarget(GameData gameData, Player player, MapUnit unit, List<Player> enemies) {
			if (!unit.HasAirMission(UnitAction.Bombing)) {
				return null;
			}
			IEnumerable<Tile> unitTiles = gameData.mapUnits
				.Where(u => enemies.Contains(u.owner) && u.IsCombatUnit() && Tile.IsTileValid(u.location) && u.IsVisibleTo(player))
				.Select(u => u.location);
			IEnumerable<Tile> cityTiles = enemies.SelectMany(e => e.cities).Select(c => c.location);
			return unitTiles.Concat(cityTiles).Distinct()
				.Where(t => player.tileKnowledge.isActiveTile(t) && unit.CanBombTile(t))
				.OrderByDescending(t => t.cityAtTile?.id != null && t.cityAtTile.id == player.campaign?.Objective)
				.ThenBy(t => t.HasCity() ? 1 : 0)
				.ThenBy(t => AirRisk(player, t))
				.ThenBy(t => player.cities.Count == 0 ? 0 : player.cities.Min(c => c.location.DistanceTo(t)))
				.FirstOrDefault();
		}

		// The enemy city whose buildings a plane with smart weapons strikes
		// instead of its ordinary target, or null. A garrison heals; a factory
		// has to be built again. Troops in the field still come first, unless
		// their owner is about to launch a spaceship, and so does the garrison
		// of the city we mean to take, whose buildings we would rather keep.
		internal static Tile PrecisionTarget(Player player, MapUnit unit, List<Player> enemies, Tile ordinary) {
			if (!unit.HasAirMission(UnitAction.PrecisionBombing)) {
				return null;
			}
			GameData game = EngineStorage.gameData;
			ID objective = player.campaign?.Objective;
			bool fieldTarget = ordinary != null && (!ordinary.HasCity() || ordinary.cityAtTile.id == objective);
			return enemies.Where(e => !fieldTarget || VictoryPlan.LaunchThreat(player, e, game) > 0)
				.SelectMany(e => e.cities)
				.Where(c => c.id != objective && player.tileKnowledge.isActiveTile(c.location)
					&& unit.CanPrecisionBombTile(c.location))
				.Select(c => (city: c, value: StrikeValue(c)))
				.Where(t => t.value > 0)
				.OrderByDescending(t => t.value)
				.ThenBy(t => AirRisk(player, t.city.location))
				.Select(t => t.city.location)
				.FirstOrDefault();
		}

		// The bomb picks a building at random, so this is an average: the
		// shields to replace it, counted double where it arms the enemy.
		private static double StrikeValue(City city) {
			return city.BombardableBuildings().Select(b => b.building)
				.Select(b => b.shieldCost * (b.productionBonus > 0 || b.airPower > 0 || b.providesVeteranGroundUnits
					|| b.providesVeteranSeaUnits || b.providesVeteranAirUnits ? 2.0 : 1.0))
				.DefaultIfEmpty(0).Average();
		}

		// Our base nearest an enemy city that the plane can rebase to, if it
		// is nearer the enemy than where the plane is.
		public static Tile ForwardBase(GameData gameData, Player player, MapUnit unit, List<Player> enemies) {
			List<Tile> enemyCities = enemies.SelectMany(e => e.cities).Select(c => c.location).Where(player.tileKnowledge.isTileKnown).ToList();
			if (enemyCities.Count == 0 || !unit.HasAirMission(UnitAction.Rebase)) {
				return null;
			}
			int Front(Tile t) => enemyCities.Min(e => e.DistanceTo(t));
			int here = Front(unit.location);
			return MapUnit.AirBases(player)
				.Where(t => unit.CanRebaseTo(t) && Front(t) < here)
				.OrderBy(Front)
				.FirstOrDefault();
		}

		// A carrier in the bomber's port, with room, that sails to war.
		public static MapUnit CarrierToBoard(Player player, MapUnit unit) {
			if (unit.IsLoaded() || !ModernizationAI.Bomber(unit.unitType) || !unit.CanRebaseTo(unit.location)
				|| !NavalWarAI.KnownTargets(player).Any()) {
				return null;
			}
			return unit.location.unitsOnTile.FirstOrDefault(u => u.owner == player && u.unitType.canCarryAircraft
				&& !u.IsFull());
		}

		// The nearest enemy city in range that we don't see now.
		public static Tile ReconTarget(Player player, MapUnit unit, List<Player> enemies) {
			if (!unit.HasAirMission(UnitAction.Recon)) {
				return null;
			}
			return enemies.SelectMany(e => e.cities).Select(c => c.location)
				.Where(t => player.tileKnowledge.isTileKnown(t) && !player.tileKnowledge.isActiveTile(t) && unit.CanReconTile(t))
				.OrderBy(t => t.DistanceTo(unit.location))
				.FirstOrDefault();
		}
	}
}
