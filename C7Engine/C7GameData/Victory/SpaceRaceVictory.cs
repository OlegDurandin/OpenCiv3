using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Being the first to launch a spaceship to Alpha Centauri (see SpaceRace).
public class SpaceRaceVictory : IVictory {
	public string Header() => "Space Race";

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		return new VictoryStatus {
			Player = player,
			SpaceshipParts = SpaceRace.PartsBuilt(player, gameData),
			SpaceshipPartsNeeded = SpaceRace.Parts(gameData).Count,
		};
	}

	public bool HasVictory(VictoryStatus status) {
		return status.SpaceshipPartsNeeded > 0 && status.SpaceshipParts >= status.SpaceshipPartsNeeded;
	}

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		VictoryStatus topRival = rivalStatuses.OrderByDescending(r => r.SpaceshipParts).FirstOrDefault();
		yield return [
			"Spaceship parts:",
			$"{status.SpaceshipPartsNeeded}",
			"Your parts:",
			$"{status.SpaceshipParts}",
			topRival?.Player?.civilization?.name ?? "",
			topRival is null ? "" : $"{topRival.SpaceshipParts}",
		];
	}
}
