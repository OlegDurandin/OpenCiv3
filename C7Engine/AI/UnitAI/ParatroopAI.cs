using System.Linq;
using C7GameData;

namespace C7Engine.AI.UnitAI;

// Troops just landed from the air (see AirTransportAI): they walk into the
// empty city they landed beside, or tear up the road of the resource they
// stand on, and then join the others.
class ParatroopAI(Tile target) : C7GameData.UnitAI {
	internal readonly Tile target = target;

	C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit unit) {
		bool enemy = target.OwningPlayer() is Player holder && PlayerRelationship.AtWar(player, holder);
		if (!enemy || !unit.movementPoints.canMove) {
			return C7GameData.UnitAI.Result.Done;
		}
		if (target.HasCity()) {
			if (!unit.location.neighbors.ContainsValue(target) || !AirTransportAI.SeenEmpty(player, target) || !unit.CanEnter(target)) {
				return C7GameData.UnitAI.Result.Done;
			}
			return C7GameData.UnitAI.MoveResult.MoveRequested(unit.Move(unit.location.DirectionTo(target)));
		}
		// The road is what carries the resource away.
		if (unit.location == target && target.IsRoaded() && unit.Pillage()) {
			return C7GameData.UnitAI.Result.InProgress;
		}
		return C7GameData.UnitAI.Result.Done;
	}

	public string SummarizePlan() => $"ParatroopAI: {target}";

	public void UpdateOnDeath() { }
}
