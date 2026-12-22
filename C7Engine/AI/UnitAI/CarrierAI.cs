using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7Engine.Pathing;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// An aircraft carrier of an AI (our own plan; Civ3's AI is unknown). At
	// war, it waits in a port for bombers to board it (AirAI), then sails to
	// the sea from which they reach the nearest enemy city, keeping a square
	// away from its coast; its planes bomb from there. Empty, or at peace, it
	// goes back to the nearest port of ours.
	class CarrierAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<CarrierAI>();

		// How many water squares near a target we try to find a way to.
		private const int StationsToTry = 5;

		private TilePath path;

		public string SummarizePlan() => "Carry planes to the enemy";

		public void UpdateOnDeath() { }

		public static List<MapUnit> Planes(MapUnit carrier) {
			return carrier.location.unitsOnTile.Where(u => u.IsLoadedIn(carrier) && u.IsAirUnit()).ToList();
		}

		private static List<Player> Enemies(Player player) {
			return EngineStorage.gameData.players.Where(p => p != player && PlayerRelationship.AtWar(player, p)).ToList();
		}

		// Whether the carrier takes planes to a war.
		public static bool Sails(Player player, MapUnit carrier) {
			return carrier.unitType.canCarryAircraft && Enemies(player).Any(e => e.cities.Count > 0);
		}

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit carrier) {
			List<Player> enemies = Enemies(player);
			List<MapUnit> planes = Planes(carrier);
			if (enemies.Count == 0 || planes.Count == 0) {
				return SailTo(carrier, Port(player, carrier));
			}

			int range = planes.Min(p => p.unitType.operationalRange);
			Tile station = path != null && Tile.IsTileValid(path.destination) && path.destination.IsWater()
				? path.destination : null;
			if (station == null || carrier.location == station) {
				station = Station(player, carrier, range, enemies);
			}
			if (station == null) {
				return SailTo(carrier, Port(player, carrier));
			}
			return SailTo(carrier, station);
		}

		private C7GameData.UnitAI.MoveResult SailTo(MapUnit carrier, Tile destination) {
			if (destination == null || carrier.location == destination) {
				carrier.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}
			if (path == null || path.destination != destination) {
				path = PathingAlgorithmChooser.GetAlgorithm(carrier).PathFrom(carrier.location, destination, carrier);
			}
			if ((path?.PathLength() ?? -1) <= 0) {
				path = null;
				carrier.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}
			return this.TryToMoveAlongPath(carrier, ref path);
		}

		// Our nearest coastal city.
		private static Tile Port(Player player, MapUnit carrier) {
			return player.cities.Select(c => c.location)
				.Where(t => t.NeighborsOcean())
				.OrderBy(t => t.DistanceTo(carrier.location))
				.FirstOrDefault();
		}

		// A water square from which the planes reach an enemy city, not next
		// to its coast, that the carrier can reach.
		private static Tile Station(Player player, MapUnit carrier, int range, List<Player> enemies) {
			IEnumerable<Tile> targets = enemies.SelectMany(e => e.cities).Select(c => c.location)
				.OrderBy(t => t.DistanceTo(carrier.location)).Take(3);
			foreach (Tile target in targets) {
				IEnumerable<Tile> candidates = target.GetTilesWithinRankDistance(range)
					.Where(t => Tile.IsTileValid(t) && t.IsWater() && t.DistanceTo(target) <= range && t.DistanceTo(target) >= 2)
					.Where(t => !t.unitsOnTile.Any(u => u.owner != player))
					.OrderBy(t => t.DistanceTo(carrier.location))
					.Take(StationsToTry);
				foreach (Tile station in candidates) {
					if (station == carrier.location) {
						return station;
					}
					TilePath way = PathingAlgorithmChooser.GetAlgorithm(carrier).PathFrom(carrier.location, station, carrier);
					if ((way?.PathLength() ?? -1) > 0) {
						log.Information($"{player}'s {carrier} heads for {station} to strike {target}");
						return station;
					}
				}
			}
			return null;
		}
	}
}
