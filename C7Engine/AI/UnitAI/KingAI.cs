using System.Linq;
using C7GameData;
using C7Engine.Pathing;
using Serilog;

namespace C7Engine.AI.UnitAI {
	// A king under regicide (our own plan): its death ends the civilization,
	// so it goes to the capital, or the nearest city if there is none, and
	// stays there fortified. Players report that Civ3's AI keeps its kings in
	// its cities too.
	class KingAI : C7GameData.UnitAI {
		private static ILogger log = Log.ForContext<KingAI>();
		private Tile destination;
		private TilePath path;

		public KingAI(MapUnit unit, Player player) {
			City refuge = player.cities.FirstOrDefault(c => c.IsCapital())
				?? player.cities.OrderBy(c => c.location.DistanceTo(unit.location)).FirstOrDefault();
			destination = refuge?.location ?? unit.location;
			if (destination != unit.location) {
				path = PathingAlgorithmChooser.GetAlgorithm(unit).PathFrom(unit.location, destination, unit);
			}
		}

		C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
			if (unit.location.cityAtTile?.owner == player) {
				unit.Fortify();
				return C7GameData.UnitAI.Result.Done;
			}
			// No city yet (the first turns): wait by the settlers.
			if (path == null || path.PathLength() <= 0) {
				unit.SkipTurn();
				return player.cities.Count == 0 ? C7GameData.UnitAI.Result.InProgress : C7GameData.UnitAI.Result.Error;
			}
			return this.TryToMoveAlongPath(unit, ref path);
		}

		public string SummarizePlan() {
			return $"KingAI: sheltering in {destination}";
		}

		public void UpdateOnDeath() { }
	}
}
