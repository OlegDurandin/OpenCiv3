using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData.Save;
using Serilog;

namespace C7GameData;

// The election of the Secretary-General of the United Nations, which wins
// the game (Civ3's diplomatic victory), as Conquests 1.22 holds it (0x4f27a3
// in Civ3Conquests.exe):
//
// - Once the United Nations is built, its owner may call an election. Whether
//   it does or not, the next chance comes 11 turns later.
// - Candidates: the owner of the United Nations, and every civilization with
//   more than a quarter of the land or of the population. If no other
//   civilization qualifies, the most populous one runs.
// - Every civilization has one vote, which it may keep; to win, a candidate
//   needs the votes of a majority of all the civilizations in the world.
// - A human always chooses, even as a candidate. An AI candidate votes for
//   itself (0x441c30); the others for the candidate they like best, and
//   abstain if they like none.
// - An AI calls an election when those gracious towards it, and itself, are a
//   majority (0x441bc0).
public static class UnitedNations {
	private static ILogger log = Log.ForContext(typeof(UnitedNations));

	public const int TurnsBetweenElections = 11;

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

	// In the order of the players, which also settles ties.
	public static List<Player> Candidates(GameData gameData) {
		Player owner = Owner(gameData);
		List<Player> civs = Voters(gameData);
		if (!civs.Contains(owner)) {
			return new();
		}
		int land = gameData.map.tiles.Count(t => t.IsCountedForDomination()) / 4;
		int population = gameData.cities.Sum(c => c.residents.Count) / 4;
		HashSet<Player> running = civs
			.Where(p => p == owner || p.tileKnowledge.DominationTiles().Count > land || Population(p) > population)
			.ToHashSet();
		if (running.Count == 1) {
			Player largest = civs.Where(p => p != owner && Population(p) > 0).MaxBy(Population);
			if (largest != null) {
				running.Add(largest);
			}
		}
		return civs.Where(running.Contains).ToList();
	}

	// Whom an AI votes for, or null to abstain.
	public static Player AIVote(GameData gameData, Player voter, List<Player> candidates) {
		if (candidates.Contains(voter)) {
			return voter;
		}
		Player favorite = null;
		int best = 0;
		foreach (Player candidate in candidates) {
			int points = Attitude.Points(voter, candidate, gameData);
			if (points < best) {
				best = points;
				favorite = candidate;
			}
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

	// Counts the votes, asking each human through askHuman (null to abstain).
	public static async Task<Election> Hold(GameData gameData, Func<Player, List<Player>, Task<Player>> askHuman) {
		Election election = new() { candidates = Candidates(gameData) };
		if (election.candidates.Count < 2)
			return election;
		List<Player> voters = Voters(gameData);
		election.voters = voters.Count;
		foreach (Player voter in voters) {
			Player vote = voter.isHuman
				? await askHuman(voter, election.candidates)
				: AIVote(gameData, voter, election.candidates);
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

	// Whether an AI owner of the United Nations expects to win an election:
	// it counts on itself and on those gracious towards it.
	public static bool AIExpectsToWin(GameData gameData, Player owner) {
		List<Player> voters = Voters(gameData);
		if (!voters.Contains(owner) || Candidates(gameData).Count < 2)
			return false;
		int votes = 1 + voters.Count(v => v != owner && Attitude.Of(v, owner, gameData) == Attitude.Band.Gracious);
		return votes * 2 > voters.Count;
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
		gameData.unitedNations.nextElectionTurn = gameData.turn + TurnsBetweenElections;
		if (!call) {
			return;
		}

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
