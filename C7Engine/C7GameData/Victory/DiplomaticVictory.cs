using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Being elected Secretary-General of the United Nations (see UnitedNations).
public class DiplomaticVictory : IVictory {
	public string Header() => "Diplomatic";

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		return new VictoryStatus {
			Player = player,
			SecretaryGeneral = gameData.unitedNations.secretaryGeneral == player.id,
		};
	}

	public bool HasVictory(VictoryStatus status) => status.SecretaryGeneral;

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		yield return [
			"Be elected Secretary-General of the UN",
			"",
			"",
			"",
			"",
			"",
		];
	}
}
