using C7Engine;
using C7Engine.AI.StrategicAI;

namespace C7GameData.AIData;

// Ranking priorities must never change diplomatic relations.
public class WarPriority : StrategicPriority {
	public override string ToString() => "WarPriority";

	public override void CalculateWeightAndMetadata(Player player) {
		calculatedWeight = PlayerRelationship.IsInAnyWar(player, EngineStorage.gameData.players)
			? 1000 : player.campaign != null ? 150 : 0;
	}
}
