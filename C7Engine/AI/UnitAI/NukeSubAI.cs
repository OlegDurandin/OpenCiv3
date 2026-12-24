using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using C7GameData.AIData;
using C7Engine.Pathing;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// A submarine that carries tactical nukes (our own plan: Civ3's AI seldom
	// loads them). At war it picks up a tactical nuke waiting in one of our
	// coastal cities, sails to the sea within striking range of the enemy city
	// MissileAI would rather hit, and fires the nuke from there.
	class NukeSubAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<NukeSubAI>();

		// How many water squares near a target we try to find a way to.
		private const int StationsToTry = 5;

		private TilePath path;

		public string SummarizePlan() => "Carry tactical nukes to the enemy";

		public void UpdateOnDeath() { }

		public static List<MapUnit> Nukes(MapUnit sub) {
			return sub.location.unitsOnTile.Where(u => u.IsLoadedIn(sub) && u.unitType.tacticalMissile).ToList();
		}

		// The player's tactical nukes waiting, unloaded, in a city a submarine
		// can reach.
		public static IEnumerable<MapUnit> WaitingNukes(Player player) {
			return player.units.Where(u => u.unitType.tacticalMissile && u.loadedOnUnitId == null
				&& Tile.IsTileValid(u.location) && u.location.HasCity() && u.location.NeighborsOcean());
		}

		// Whether the submarine has nukes to carry to a war.
		public static bool Wanted(Player player, MapUnit sub) {
			if (!sub.unitType.canCarryTacticalMissiles || !Tile.IsTileValid(sub.location))
				return false;
			if (!PlayerRelationship.IsInAnyWar(player, EngineStorage.gameData.players))
				return false;
			return Nukes(sub).Count > 0 || WaitingNukes(player).Any();
		}

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit sub) {
			List<Player> enemies = EngineStorage.gameData.players.Where(p => p != player && PlayerRelationship.AtWar(player, p)).ToList();
			if (enemies.Count == 0)
				return C7GameData.UnitAI.Result.Done;

			foreach (MapUnit waiting in WaitingNukes(player).Where(n => n.location == sub.location).ToList()) {
				if (!waiting.GetTransportsToBoard(sub.location).Contains(sub))
					break;
				log.Information($"{player}'s {waiting} boards {sub}");
				waiting.BoardTransport(sub);
			}

			List<MapUnit> nukes = Nukes(sub);
			foreach (MapUnit nuke in nukes) {
				Tile target = MissileAI.NuclearTarget(player, nuke, enemies);
				if (target != null) {
					log.Information($"{player}'s {nuke} on {sub} strikes {target}");
					return C7GameData.UnitAI.MoveResult.MoveRequested(Strike(nuke, target));
				}
			}

			if (nukes.Count == 0) {
				MapUnit waiting = WaitingNukes(player).OrderBy(n => n.location.DistanceTo(sub.location)).FirstOrDefault();
				if (waiting == null)
					return C7GameData.UnitAI.Result.Done;
				return SailTo(sub, waiting.location);
			}

			if (!enemies.Any(e => MissileAI.MayEscalate(player, e))) {
				path = null;
				sub.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}

			Tile station = path != null && Tile.IsTileValid(path.destination) && path.destination.IsWater()
				? path.destination : null;
			if (station == null || sub.location == station) {
				station = Station(player, sub, nukes[0], enemies);
			}
			if (station == null || sub.location == station) {
				sub.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}
			return SailTo(sub, station);
		}

		private C7GameData.UnitAI.MoveResult SailTo(MapUnit sub, Tile destination) {
			if (sub.location == destination) {
				sub.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}
			if (path == null || path.destination != destination) {
				path = PathingAlgorithmChooser.GetAlgorithm(sub).PathFrom(sub.location, destination, sub);
			}
			if ((path?.PathLength() ?? -1) <= 0) {
				path = null;
				return C7GameData.UnitAI.Result.Error;
			}
			return this.TryToMoveAlongPath(sub, ref path);
		}

		// A water square within the nuke's range of the city it would rather
		// strike, that the submarine can reach.
		private static Tile Station(Player player, MapUnit sub, MapUnit nuke, List<Player> enemies) {
			int range = nuke.StrikeRange();
			foreach (Tile target in MissileAI.SafeNuclearTargets(player, enemies).Take(3)) {
				IEnumerable<Tile> candidates = target.GetTilesWithinRankDistance(range)
					.Where(t => Tile.IsTileValid(t) && t.IsWater() && t.DistanceTo(target) <= range)
					.Where(t => !t.unitsOnTile.Any(u => u.owner != player))
					.OrderBy(t => t.DistanceTo(sub.location))
					.Take(StationsToTry);
				foreach (Tile station in candidates) {
					if (station == sub.location)
						return station;
					TilePath way = PathingAlgorithmChooser.GetAlgorithm(sub).PathFrom(sub.location, station, sub);
					if ((way?.PathLength() ?? -1) > 0)
						return station;
				}
			}
			return null;
		}

		private static async Task<bool> Strike(MapUnit nuke, Tile target) {
			await nuke.Bombard(target);
			return true;
		}
	}
}
