using C7GameData;

namespace C7Engine.AI.UnitAI;

// Individual orders use the same stations and navigation as fleet orders.
class CarrierAI : C7GameData.UnitAI {
	public string SummarizePlan() => "Carry planes to the enemy";

	public void UpdateOnDeath() { }

	C7GameData.UnitAI.MoveResult C7GameData.UnitAI.PlayTurnImpl(Player player, MapUnit carrier) =>
		C7GameData.UnitAI.MoveResult.MoveRequested(NavalWarAI.MoveCarrier(player, carrier));
}
