using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData.Save;
using Serilog;

namespace C7GameData;

// The election of the Secretary-General of the United Nations, which wins
// the game (Civ3's diplomatic victory), per the Civilopedia, the manual and
// the CivFanatics Civ3 FAQ:
//
// - Once the United Nations is built, its owner may call an election; if it
//   does, the next chance comes 11 turns later, if not, the next turn.
// - Candidates: the owner of the United Nations, and the civilizations with
//   at least 25% of the land or of the population, three at most. If no
//   other civilization qualifies, the most populous one runs.
// - Every civilization has one vote; to win, a candidate needs the votes of
//   a majority of all the civilizations in the world.
//
// How the AI votes, and when an AI owner calls an election, are our own
// model: candidates vote for themselves; others never vote for a civ they
// are at war with or have not met, vote for the one they like best, and
// abstain when they are furious with all of them. An AI calls an election
// only when it expects to win it.
public static class UnitedNations {
	private static ILogger log = Log.ForContext(typeof(UnitedNations));

	public const int TurnsBetweenElections = 11;
	public const int CandidateShare = 25;
	public const int MaxCandidates = 3;

	// What the election state saved with the game holds.
	public class State {
		public int nextElectionTurn = 0;
		public ID secretaryGeneral;
	}

	public class Election {
		public List<Player> candidates = new();
		// Who each civilization voted for; abstentions are left out.
		public Dictionary<Player, Player> votes = new();
		public int voters;
		public Player winner;

		public int VotesFor(Player candidate) => votes.Values.Count(v => v == candidate);
	}

	public static bool Enabled(GameData gameData) => gameData.victoryConditions is { AllowDiplomaticVictory: true };

	public static City Headquarters(GameData gameData) {
		return gameData.cities.Find(c => c.constructed_buildings.Any(b => b.building.HasWonderFlag(SaveBuilding.WonderFlag.AllowDiplomaticVictory)));
	}

	public static Player Owner(GameData gameData) => Headquarters(gameData)?.owner;

	public static List<Player> Voters(GameData gameData) {
		return gameData.players.Where(p => !p.isBarbarians && !p.defeated && p.isIncludedInGame).ToList();
	}

	public static int Population(Player p) => p.cities.Sum(c => c.residents.Count);

	// The player's share, in percent, of the land counted for domination.
	public static float LandShare(Player p, GameData gameData) {
		int all = gameData.map.tiles.Count(t => t.IsCountedForDomination());
		return all == 0 ? 0 : p.tileKnowledge.DominationTiles().Count * 100f / all;
	}

	public static float PopulationShare(Player p, GameData gameData) {
		int all = gameData.cities.Sum(c => c.residents.Count);
		return all == 0 ? 0 : Population(p) * 100f / all;
	}

	public static List<Player> Candidates(GameData gameData) {
		Player owner = Owner(gameData);
		List<Player> others = Voters(gameData);
		if (!others.Remove(owner)) {
			return new();
		}
		List<Player> qualified = others
			.Where(p => LandShare(p, gameData) >= CandidateShare || PopulationShare(p, gameData) >= CandidateShare)
			.OrderByDescending(Population)
			.Take(MaxCandidates - 1)
			.ToList();
		if (qualified.Count == 0) {
			Player largest = others.OrderByDescending(Population).FirstOrDefault();
			if (largest != null) {
				qualified.Add(largest);
			}
		}
		return qualified.Prepend(owner).ToList();
	}

	// Whom an AI votes for, or null to abstain.
	public static Player AIVote(GameData gameData, Player voter, List<Player> candidates) {
		if (candidates.Contains(voter)) {
			return voter;
		}
		List<Player> eligible = candidates
			.Where(c => voter.playerRelationships.ContainsKey(c.id) && !PlayerRelationship.AtWar(voter, c))
			.ToList();
		Player favorite = eligible.OrderBy(c => Attitude.Points(voter, c, gameData)).FirstOrDefault();
		if (favorite == null || Attitude.Of(voter, favorite, gameData) == Attitude.Band.Furious) {
			return null;
		}
		return favorite;
	}

	// The votes each candidate would get if the election were held now:
	// candidates vote for themselves, the AIs as AIVote says; a human who
	// isn't a candidate is left out, as no one knows how they will vote.
	public static Dictionary<Player, int> ExpectedVotes(GameData gameData, List<Player> candidates) {
		Dictionary<Player, int> votes = candidates.ToDictionary(c => c, c => 0);
		foreach (Player voter in Voters(gameData)) {
			Player choice = candidates.Contains(voter) ? voter : voter.isHuman ? null : AIVote(gameData, voter, candidates);
			if (choice != null) {
				votes[choice]++;
			}
		}
		return votes;
	}

	public static bool Wins(Election election, Player candidate) => election.VotesFor(candidate) * 2 > election.voters;

	// Counts the votes, asking each human that isn't a candidate through
	// askHuman (null to abstain).
	public static async Task<Election> Hold(GameData gameData, Func<Player, List<Player>, Task<Player>> askHuman) {
		Election election = new() { candidates = Candidates(gameData) };
		if (election.candidates.Count < 2)
			return election;
		List<Player> voters = Voters(gameData);
		election.voters = voters.Count;
		foreach (Player voter in voters) {
			Player vote;
			if (election.candidates.Contains(voter)) {
				vote = voter;
			} else if (voter.isHuman) {
				vote = await askHuman(voter, election.candidates);
			} else {
				vote = AIVote(gameData, voter, election.candidates);
			}
			if (vote != null && election.candidates.Contains(vote)) {
				election.votes[voter] = vote;
			}
		}
		election.winner = election.candidates.FirstOrDefault(c => Wins(election, c));
		if (election.winner != null) {
			gameData.unitedNations.secretaryGeneral = election.winner.id;
		}
		log.Information($"UN election: {string.Join(", ", election.candidates.Select(c => $"{c} {election.VotesFor(c)}"))} of {election.voters}; winner {election.winner}");
		return election;
	}

	// Whether an AI owner of the United Nations expects to win an election,
	// counting on no vote from the humans that aren't candidates.
	public static bool AIExpectsToWin(GameData gameData, Player owner) {
		List<Player> candidates = Candidates(gameData);
		if (candidates.Count < 2 || owner != candidates[0])
			return false;
		int votes = Voters(gameData).Count(v => v == owner
			|| (!candidates.Contains(v) && !v.isHuman && AIVote(gameData, v, candidates) == owner));
		return votes * 2 > Voters(gameData).Count;
	}

	// At the end of the turn: the owner of the United Nations may call an
	// election. A human owner is asked with MsgUNCallElection, a human
	// voter with MsgUNVote; the result goes to the humans with
	// MsgUNElectionResult.
	public static async Task DoTurn(GameData gameData) {
		if (!Enabled(gameData) || gameData.gameOver || gameData.unitedNations.secretaryGeneral != null
			|| gameData.turn < gameData.unitedNations.nextElectionTurn) {
			return;
		}
		Player owner = Owner(gameData);
		if (owner == null || owner.defeated || Candidates(gameData).Count < 2) {
			return;
		}

		bool call;
		if (owner.isHuman) {
			new MsgUNCallElection(owner).send();
			call = (await EngineStorage.WaitForMessageToEngine<MsgUNCallElectionAnswer>()).call;
		} else {
			call = AIExpectsToWin(gameData, owner);
		}
		if (!call) {
			gameData.unitedNations.nextElectionTurn = gameData.turn + 1;
			return;
		}
		gameData.unitedNations.nextElectionTurn = gameData.turn + TurnsBetweenElections;

		Election election = await Hold(gameData, async (human, candidates) => {
			new MsgUNVote(human, candidates).send();
			MsgUNVoteAnswer answer = await EngineStorage.WaitForMessageToEngine<MsgUNVoteAnswer>();
			return candidates.Find(c => c.id == answer.candidate);
		});
		foreach (Player human in Voters(gameData).Where(p => p.isHuman)) {
			new MsgUNElectionResult(human, election).send();
		}
	}
}
