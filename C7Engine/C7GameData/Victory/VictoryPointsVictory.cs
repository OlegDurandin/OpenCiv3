using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Reaching the victory point limit (see VictoryPoints).
public class VictoryPointsVictory : IVictory {
	public string Header() => "Victory Points";

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		return new VictoryStatus {
			Player = player,
			VictoryPoints = VictoryPoints.OfSide(gameData, player),
			VictoryPointsNeeded = gameData.rules.VictoryPointLimit,
		};
	}

	public bool HasVictory(VictoryStatus status) {
		return status.VictoryPointsNeeded > 0 && status.VictoryPoints >= status.VictoryPointsNeeded;
	}

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		VictoryStatus topRival = rivalStatuses.OrderByDescending(r => r.VictoryPoints).FirstOrDefault();
		yield return [
			"Victory points:",
			$"{status.VictoryPointsNeeded}",
			"Your points:",
			$"{status.VictoryPoints}",
			topRival?.Player?.civilization?.name ?? "",
			topRival is null ? "" : $"{topRival.VictoryPoints}",
		];
		yield return ["...or the most at the end of the game", "", "", "", "", ""];
	}
}
