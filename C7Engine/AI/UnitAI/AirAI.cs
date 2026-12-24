using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// Planes of an AI (our own simple plan; Civ3's AI is unknown): fighters
	// fly air superiority over their base; bombers bomb the enemy units
	// nearest our cities, else enemy cities, in range; a bomber with nothing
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
				.OrderByDescending(c => c.IsCapital())
				.ThenByDescending(c => c.CurrentProductionYield().useful)
				.Select(c => c.location).FirstOrDefault();
		}

		private static async Task<bool> Bomb(MapUnit unit, Tile target) {
			await unit.Bombard(target);
			return unit.hitPointsRemaining > 0;
		}

		// Commit short-range bombers first. Recheck each target after every
		// sortie so spare aircraft can support another front or rebase.
		internal static async Task SupportAssaults(Player player, HashSet<MapUnit> assigned, IEnumerable<Tile> objectives) {
			var targets = objectives.Distinct().Where(player.tileKnowledge.isActiveTile)
				.Where(t => !t.HasCity() || PlayerRelationship.AtWar(player, t.cityAtTile.owner)).ToList();
			if (targets.Count == 0) {
				return;
			}
			var bombers = player.units.Where(u => ModernizationAI.Bomber(u.unitType) && u.CanFlyMission()
				&& !assigned.Contains(u)).OrderBy(u => u.unitType.operationalRange).ToList();
			foreach (var bomber in bombers) {
				foreach (Tile tile in targets) {
					if (!player.tileKnowledge.isActiveTile(tile) || !bomber.CanBombardTile(tile, out var kind)
						|| kind != MapUnit.BombardTarget.Unit) {
						continue;
					}
					MapUnit defender = tile.FindTopDefenderForBombard(bomber);
					if (defender.owner.isBarbarians || !PlayerRelationship.AtWar(player, defender.owner)) {
						continue;
					}
					PlayerAI.AssignForTurn(bomber, assigned);
					await bomber.Bombard(tile);
					break;
				}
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
				.OrderBy(t => t.HasCity() ? 1 : 0)
				.ThenBy(t => player.cities.Count == 0 ? 0 : player.cities.Min(c => c.location.DistanceTo(t)))
				.FirstOrDefault();
		}

		// Our base nearest an enemy city that the plane can rebase to, if it
		// is nearer the enemy than where the plane is.
		public static Tile ForwardBase(GameData gameData, Player player, MapUnit unit, List<Player> enemies) {
			List<Tile> enemyCities = enemies.SelectMany(e => e.cities).Select(c => c.location).ToList();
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
				.Where(t => !player.tileKnowledge.isActiveTile(t) && unit.CanReconTile(t))
				.OrderBy(t => t.DistanceTo(unit.location))
				.FirstOrDefault();
		}
	}
}
