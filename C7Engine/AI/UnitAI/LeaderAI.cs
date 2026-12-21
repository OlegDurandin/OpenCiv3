using System.Linq;
using C7GameData;
using C7GameData.AIData;
using C7Engine.Pathing;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// A military great leader: get to the nearest city, then create an army
	// there if the civilization can support one, or else finish the city's
	// building. A leader that can do neither waits in the city.
	//
	// A scientific leader rushes a great wonder if its city builds one, and
	// otherwise starts an Age of Science.
	class LeaderAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<LeaderAI>();
		private Tile destination;
		private TilePath path;

		public LeaderAI(MapUnit unit, Player player) {
			City nearest = player.cities
				.OrderBy(c => c.location.DistanceTo(unit.location))
				.FirstOrDefault();
			destination = nearest?.location ?? unit.location;
			if (destination != unit.location) {
				path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, destination, unit);
			}
		}

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			if (unit.location.cityAtTile?.owner == player && unit.IsScientificLeader()) {
				bool buildsGreatWonder = unit.location.cityAtTile.itemBeingProduced is Building { greatWonderProperties: not null };
				if (buildsGreatWonder && unit.HurryBuilding()) {
					log.Information($"{player} rushed a wonder with a scientific leader");
					return C7GameData.UnitAI.Result.Done;
				}
				unit.StartScienceAge();
				log.Information($"{player} started an Age of Science");
				return C7GameData.UnitAI.Result.Done;
			}
			if (unit.location.cityAtTile?.owner == player) {
				if (MapUnit.CanSupportAnotherArmy(player) && unit.BuildArmy() != null) {
					log.Information($"{player} built an army with a leader");
					return C7GameData.UnitAI.Result.Done;
				}
				if (unit.HurryBuilding()) {
					log.Information($"{player} hurried a building with a leader");
					return C7GameData.UnitAI.Result.Done;
				}
				// Nothing to do yet: wait for a building to hurry.
				unit.SkipTurn();
				return C7GameData.UnitAI.Result.InProgress;
			}

			if (path == null || path.PathLength() <= 0) {
				unit.SkipTurn();
				return C7GameData.UnitAI.Result.Error;
			}
			return this.TryToMoveAlongPath(unit, ref path);
		}

		public string SummarizePlan() {
			return $"LeaderAI: going to {destination}";
		}

		public void UpdateOnDeath() { }

		// Loads the units in the army's city into it, best attackers first,
		// leaving the city at least one defender of its own.
		public static void FillArmy(MapUnit army, Player player) {
			if (!army.IsArmy() || army.IsFull() || army.location.cityAtTile?.owner != player) {
				return;
			}
			var units = army.location.unitsOnTile
				.Where(u => u.owner == player && u != army && !u.IsLoaded() && u.CanJoinArmy() && u.unitType.attack > 0)
				.OrderByDescending(u => u.unitType.attack)
				.ToList();
			bool loadedAny = false;
			foreach (MapUnit unit in units) {
				if (army.IsFull()) {
					break;
				}
				int otherDefenders = army.location.unitsOnTile.Count(u => u != unit && u.owner == player && !u.IsLoaded() && !u.IsArmy() && u.CanDefendOnLand());
				if (otherDefenders < 1) {
					continue;
				}
				unit.currentAI?.UpdateOnDeath();
				unit.currentAI = null;
				unit.BoardTransport(army);
				loadedAny = true;
			}
			if (loadedAny) {
				army.Wake();
				army.currentAI = null;
			}
		}
	}
}
