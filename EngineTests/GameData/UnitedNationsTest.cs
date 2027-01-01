using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Elections for Secretary-General of the United Nations, in a real
// generated game.
public class UnitedNationsTest : IClassFixture<SaveGameFixture> {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData gameData;
	private readonly List<Player> civs;
	private readonly Player owner;
	private readonly City headquarters;

	public UnitedNationsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		gameData = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(gameData);
		EngineStorage.messagesToUI.Clear();
		gameData.victoryConditions = new VictoryConditions { AllowDiplomaticVictory = true };

		civs = UnitedNations.Voters(gameData);
		foreach (Player a in civs) {
			foreach (Player b in civs.Where(b => b != a)) {
				a.EnsureRelationshipExists(b);
			}
		}
		foreach (Player civ in civs) {
			Tile site = gameData.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && t.cityAtTile == null
				&& t.unitsOnTile.Count == 0 && t.OwningPlayer() == null && gameData.cities.All(c => c.location.DistanceTo(t) >= 6));
			CityInteractions.BuildCity(site, civ, $"{civ.civilization.name} Town");
		}
		owner = civs.First(p => !p.isHuman);
		headquarters = owner.cities[0];
		headquarters.AddBuilding(gameData.Buildings.Find(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowDiplomaticVictory)));
	}

	// Everyone who isn't a candidate adores the owner.
	private void EveryoneLovesTheOwner() {
		foreach (Player civ in civs.Where(c => c != owner)) {
			civ.playerRelationships[owner.id].attitudeMemory = -100;
		}
	}

	private static Task<Player> Abstain(Player human, List<Player> candidates) => Task.FromResult<Player>(null);

	[Fact]
	public async Task ExcludedOwnerCannotCallOrWinAnElection() {
		EveryoneLovesTheOwner();
		owner.isIncludedInGame = false;
		Assert.Empty(UnitedNations.Candidates(gameData));
		Assert.False(UnitedNations.AIExpectsToWin(gameData, owner));
		var election = await UnitedNations.Hold(gameData, (_, _) => throw new System.InvalidOperationException());
		Assert.Empty(election.votes);
		Assert.Null(election.winner);
	}

	[Fact]
	public void TheOwnerAndTheLargestCivRun() {
		headquarters.residents.Add(new CityResident { nationality = owner.civilization, city = headquarters });
		Player largest = civs.First(c => c != owner);
		City city = largest.cities[0];
		for (int i = 0; i < 3; i++) {
			city.residents.Add(new CityResident { nationality = largest.civilization, city = city });
		}

		List<Player> candidates = UnitedNations.Candidates(gameData);

		Assert.Contains(owner, candidates);
		Assert.Contains(largest, candidates);
		Assert.Equal(civs.Where(candidates.Contains), candidates);
	}

	// Strictly more than a quarter, whole citizens, and no limit of three.
	[Fact]
	public void EveryCivWithMoreThanAQuarterOfThePopulationRuns() {
		void Resize(Player civ, int size) {
			City city = civ.cities[0];
			while (city.residents.Count > size) city.residents.RemoveAt(0);
			while (city.residents.Count < size) city.residents.Add(new CityResident { nationality = civ.civilization, city = city });
		}
		Assert.True(civs.Count >= 4);
		List<Player> large = civs.Where(c => c != owner).Take(3).ToList();
		foreach (Player civ in civs) {
			Resize(civ, 1);
		}
		large.ForEach(civ => Resize(civ, 20 * civs.Count));
		Assert.Equal(4, UnitedNations.Candidates(gameData).Count);

		// 20 of 80 isn't more than a quarter, 21 of 81 is.
		Resize(large[2], 1);
		Resize(large[1], 20);
		Resize(large[0], 80 - 20 - (civs.Count - 2));
		Assert.Equal(80, gameData.cities.Sum(c => c.residents.Count));
		Assert.Equal([owner, large[0]], UnitedNations.Candidates(gameData).OrderBy(c => c != owner));
		Resize(large[1], 21);
		Assert.Contains(large[1], UnitedNations.Candidates(gameData));
	}

	[Fact]
	public void TheVictoryStatusShowsTheExpectedVotes() {
		EveryoneLovesTheOwner();
		List<Player> candidates = UnitedNations.Candidates(gameData);
		int humans = civs.Count(c => c.isHuman && !candidates.Contains(c));

		VictoryStatus status = new DiplomaticVictory().Evaluate(owner, gameData);

		Assert.Equal(owner, status.UNOwner);
		Assert.Equal(civs.Count / 2 + 1, status.VotesNeeded);
		Assert.Equal(candidates, status.UNCandidates.Select(c => c.candidate).ToList());
		// Every AI that isn't a candidate votes for the owner; a human's vote isn't counted.
		Assert.Equal(civs.Count - (candidates.Count - 1) - humans, status.UNCandidates.Single(c => c.candidate == owner).votes);
		Assert.Contains(status.UNCandidates, c => c.candidate != owner && c.votes == 1);
	}

	[Fact]
	public void TheAIVotesForTheOneItLikesBestOrAbstains() {
		List<Player> candidates = UnitedNations.Candidates(gameData);
		Player voter = civs.First(c => !candidates.Contains(c) && !c.isHuman);
		Assert.Equal(owner, UnitedNations.AIVote(gameData, owner, candidates));

		voter.playerRelationships[owner.id].attitudeMemory = -100;
		Assert.Equal(owner, UnitedNations.AIVote(gameData, voter, candidates));

		voter.DeclareWarOn(owner, gameData.turn);
		Assert.NotEqual(owner, UnitedNations.AIVote(gameData, voter, candidates));
	}

	[Fact]
	public void AnIndifferentAIAbstains() {
		List<Player> candidates = UnitedNations.Candidates(gameData);
		Player voter = civs.First(c => !candidates.Contains(c) && !c.isHuman);
		foreach (Player candidate in candidates) {
			PlayerRelationship r = voter.playerRelationships[candidate.id];
			r.attitudeMemory -= Attitude.Points(voter, candidate, gameData);
			Assert.Equal(0, Attitude.Points(voter, candidate, gameData));
		}
		Assert.Null(UnitedNations.AIVote(gameData, voter, candidates));

		voter.playerRelationships[owner.id].attitudeMemory -= 4;
		Assert.Equal(owner, UnitedNations.AIVote(gameData, voter, candidates));
	}

	// A human candidate may abstain or even vote for another.
	[Fact]
	public async Task AHumanCandidateIsAskedToo() {
		Player human = civs.First(c => c.isHuman);
		City city = human.cities[0];
		for (int i = 0; i < 50; i++) {
			city.residents.Add(new CityResident { nationality = human.civilization, city = city });
		}
		Assert.Contains(human, UnitedNations.Candidates(gameData));

		UnitedNations.Election election = await UnitedNations.Hold(gameData, Abstain);
		Assert.DoesNotContain(human, election.votes.Keys);
		election = await UnitedNations.Hold(gameData, (_, _) => Task.FromResult(owner));
		Assert.Equal(owner, election.votes[human]);
	}

	[Fact]
	public void AFuriousAIAbstains() {
		List<Player> candidates = UnitedNations.Candidates(gameData);
		Player voter = civs.First(c => !candidates.Contains(c) && !c.isHuman);
		foreach (Player candidate in candidates) {
			voter.playerRelationships[candidate.id].attitudeMemory = 100;
		}
		Assert.Null(UnitedNations.AIVote(gameData, voter, candidates));
	}

	[Fact]
	public async Task AMajorityOfAllCivsWinsTheGame() {
		EveryoneLovesTheOwner();

		UnitedNations.Election election = await UnitedNations.Hold(gameData, Abstain);

		Assert.Equal(civs.Count, election.voters);
		Assert.Equal(owner, election.winner);
		Assert.True(election.VotesFor(owner) * 2 > civs.Count);
		DiplomaticVictory victory = new();
		Assert.True(victory.HasVictory(victory.Evaluate(owner, gameData)));
	}

	[Fact]
	public async Task WithoutAMajorityTheElectionIsInconclusive() {
		List<Player> candidates = UnitedNations.Candidates(gameData);
		foreach (Player civ in civs) {
			foreach (Player candidate in candidates.Where(c => c != civ)) {
				civ.playerRelationships[candidate.id].attitudeMemory = 100;
			}
		}

		UnitedNations.Election election = await UnitedNations.Hold(gameData, Abstain);

		Assert.Null(election.winner);
		Assert.Null(gameData.unitedNations.secretaryGeneral);
	}

	[Fact]
	public async Task AnAIOwnerCallsTheElectionOnlyWhenItExpectsToWin() {
		foreach (Player human in civs.Where(c => c.isHuman)) {
			human.isHuman = false;
		}
		foreach (Player civ in civs.Where(c => c != owner)) {
			civ.playerRelationships[owner.id].attitudeMemory = 100;
		}
		int turn = gameData.turn;

		await UnitedNations.DoTurn(gameData);
		Assert.Null(gameData.unitedNations.secretaryGeneral);
		// Passing up the chance takes as long as an election.
		Assert.Equal(turn + 11, gameData.unitedNations.nextElectionTurn);

		EveryoneLovesTheOwner();
		gameData.turn = turn + 10;
		await UnitedNations.DoTurn(gameData);
		Assert.Null(gameData.unitedNations.secretaryGeneral);
		gameData.turn = turn + 11;
		await UnitedNations.DoTurn(gameData);
		Assert.Equal(owner.id, gameData.unitedNations.secretaryGeneral);
		Assert.Equal(turn + 22, gameData.unitedNations.nextElectionTurn);
	}

	[Fact]
	public void TheElectionStateIsSaved() {
		gameData.unitedNations.nextElectionTurn = 42;
		gameData.unitedNations.secretaryGeneral = owner.id;

		C7GameData.GameData loaded = SaveGame.FromGameData(gameData).Clone().ToGameData(fixture.behaviors);

		Assert.Equal(42, loaded.unitedNations.nextElectionTurn);
		Assert.Equal(owner.id, loaded.unitedNations.secretaryGeneral);
		Assert.Contains(loaded.victories, v => v is DiplomaticVictory);
	}

	[Fact]
	public async Task NoElectionsWhenDiplomaticVictoryIsOff() {
		gameData.victoryConditions.AllowDiplomaticVictory = false;
		foreach (Player human in civs.Where(c => c.isHuman)) {
			human.isHuman = false;
		}
		EveryoneLovesTheOwner();

		await UnitedNations.DoTurn(gameData);

		Assert.Null(gameData.unitedNations.secretaryGeneral);
	}
}
