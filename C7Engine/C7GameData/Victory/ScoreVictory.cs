using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;

namespace C7Engine;

public class ScoreVictory : IVictory {

	public string Header() => "Score";

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		// A coalition's score is summed.
		return new VictoryStatus {
			Player = player,
			Score = Coalition.Score(gameData, player),
			TurnScore = Coalition.LivingMembers(gameData, player).Sum(p => ComputeTurnScore(p, gameData)),
		};
	}

	public bool HasVictory(VictoryStatus status) {
		return false;
	}

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		yield return TurnScorePrint(status, rivalStatuses);
		yield return ScorePrint(status, rivalStatuses);
	}

	private string[] TurnScorePrint(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		var topRivalByScore = rivalStatuses.OrderByDescending(r => r.TurnScore).FirstOrDefault();

		var topRival = topRivalByScore?.Player?.civilization?.name ?? "";
		var topRivalScore = topRivalByScore == null ? "" : $"{topRivalByScore.TurnScore}";

		return [
			"",
			"",
			"Turn Score:",
			$"{status.TurnScore}",
			topRival,
			topRivalScore
		];
	}

	private string[] ScorePrint(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		var topRivalByScore = rivalStatuses.OrderByDescending(r => r.Score).FirstOrDefault();

		var topRival = topRivalByScore?.Player?.civilization?.name ?? "";
		var topRivalScore = topRivalByScore == null ? "" : $"{topRivalByScore.Score}";

		return [
			"Tie-breaker at time limit",
			"",
			"Current score:",
			$"{status.Score}",
			topRival,
			topRivalScore
		];
	}

	public static int ComputeTurnScore(Player player, GameData gameData) {
		List<Tile> scoredTiles = player.tileKnowledge.ScoreTiles();

		List<CityResident> citizens = player.cities.SelectMany(c => c.residents.Where(r => r.citizenType.IsDefaultCitizen)).ToList();

		int happyCitizens = citizens.Count(c => c.mood == CityResident.Mood.Happy);
		int contentCitizens = citizens.Count(c => c.mood == CityResident.Mood.Content);
		int specialists = player.cities.Sum(c => c.residents.Count(r => !r.citizenType.IsDefaultCitizen));

		// One point each, like a square of land (players, CivFanatics 418991).
		int futureTechs = player.futureTechs;

		// 1 for Chieftain, 2 for Warlord, 3 for Regent, etc.
		int difficultyFactor = Math.Max(1, gameData.DifficultyIndex + 1);
		return (scoredTiles.Count + 2 * happyCitizens + contentCitizens + specialists + futureTechs) * difficultyFactor;
	}
}
