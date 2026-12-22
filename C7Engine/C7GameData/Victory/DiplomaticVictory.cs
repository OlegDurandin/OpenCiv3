using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// Being elected Secretary-General of the United Nations (see UnitedNations).
public class DiplomaticVictory : IVictory {
	public string Header() => "Diplomatic";

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		List<Player> candidates = UnitedNations.Candidates(gameData);
		Dictionary<Player, int> votes = UnitedNations.ExpectedVotes(gameData, candidates);
		return new VictoryStatus {
			Player = player,
			SecretaryGeneral = gameData.unitedNations.secretaryGeneral == player.id,
			UNOwner = UnitedNations.Owner(gameData),
			NextElectionTurn = System.Math.Max(gameData.turn, gameData.unitedNations.nextElectionTurn),
			VotesNeeded = UnitedNations.Voters(gameData).Count / 2 + 1,
			UNCandidates = candidates.Select(c => (c, votes.GetValueOrDefault(c))).ToList(),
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
		if (status.UNOwner == null) {
			yield return ["The United Nations has not been built yet.", "", "", "", "", ""];
			yield break;
		}
		yield return ["Home of the United Nations:", "", status.UNOwner.civilization.name, "", "", ""];
		yield return ["An election may be called on turn:", $"{status.NextElectionTurn}", "Votes needed:", $"{status.VotesNeeded}", "", ""];
		if (status.UNCandidates.Count < 2) {
			yield return ["No one stands against the owner: no election can be held.", "", "", "", "", ""];
			yield break;
		}
		bool first = true;
		foreach ((Player candidate, int votes) in status.UNCandidates) {
			yield return [first ? "Candidates, with the votes they would get today:" : "", "", candidate.civilization.name, $"{votes}", "", ""];
			first = false;
		}
	}
}
