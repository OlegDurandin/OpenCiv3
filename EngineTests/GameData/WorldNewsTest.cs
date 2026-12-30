using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class WorldNewsTest : IClassFixture<SaveGameFixture>, IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player us, them;
	private readonly City ours, theirs;

	public WorldNewsTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		EngineStorage.animationsEnabled = false;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		us = game.players.First(p => p.isHuman);
		them = game.players.First(p => !p.isHuman && !p.isBarbarians);
		ours = CityInteractions.BuildCity(us.units[0].location, us, "Ours");
		theirs = CityInteractions.BuildCity(them.units[0].location, them, "Theirs");
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	private Building Named(string name) => game.Buildings.Find(b => b.name == name);

	private List<string> News() {
		EngineStorage.messagesToUI.Clear();
		WorldNews.DoTurn(game);
		return EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>().Select(m => m.message).ToList();
	}

	private void Meet() {
		if (!us.playerRelationships.ContainsKey(them.id)) us.playerRelationships[them.id] = new PlayerRelationship();
		if (!them.playerRelationships.ContainsKey(us.id)) them.playerRelationships[us.id] = new PlayerRelationship();
	}

	[Fact]
	public void ARivalsWonderIsToldOnceAndOnlyOfThoseWeMet() {
		Meet();
		theirs.SetItemBeingProduced(game.unitPrototypes.Find(u => u.name == "Warrior"));
		Assert.Empty(News());
		theirs.SetItemBeingProduced(Named("The Pyramids"));
		Assert.Contains("The Pyramids", Assert.Single(News()));
		Assert.Empty(News());

		us.playerRelationships.Clear();
		theirs.SetItemBeingProduced(Named("The Oracle"));
		Assert.Empty(News());
	}

	[Fact]
	public void WhatWasGoingOnWhenTheGameWasLoadedIsNotNews() {
		Meet();
		theirs.SetItemBeingProduced(Named("The Pyramids"));
		Assert.Empty(News());
	}

	[Fact]
	public void ALostResourceIsReported() {
		Resource wine = game.Resources.Find(r => r.Key == "Wines");
		News();
		us.knownSupplies.Add(wine);
		Assert.Contains("We have lost our supply of", Assert.Single(News()));
		Assert.Empty(News());
	}

	[Fact]
	public void ATechCanMakeOurWonderObsolete() {
		Building wonder = game.Buildings.First(b => b.IsGreatWonder() && b.renderedObsoleteBy != null);
		ours.AddBuilding(wonder);
		EngineStorage.messagesToUI.Clear();
		us.AcquireTechs(game, [wonder.renderedObsoleteBy]);
		Assert.Contains(EngineStorage.messagesToUI.OfType<MsgShowTemporaryPopup>(),
			m => m.message == $"The discovery of {wonder.renderedObsoleteBy.Name} makes {wonder.name} obsolete.");
	}

	[Theory]
	[InlineData(10, true)]
	[InlineData(5, false)]
	[InlineData(1, true)]
	public void TheEndIsAnnouncedAhead(int left, bool told) {
		game.turn = game.timeOptions.turnLimit - left;
		News();
		Assert.Equal(told, EngineStorage.messagesToUI.OfType<MsgFinalYears>().Any(m => m.turnsLeft == left));
	}

	[Fact]
	public void HalfTheCitizensAreWomenAndStaySo() {
		for (int i = 0; i < 3; i++) ours.AddDefaultCitizen(game);
		Assert.Equal([false, true, false, true], ours.residents.Select(r => r.woman));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		Assert.Equal([false, true, false, true], loaded.cities.Single(c => c.id == ours.id).residents.Select(r => r.woman));
	}

	[Fact]
	public void BonusTroopsRequireAnEligibleCombatUnit() {
		int before = them.units.Count;
		Player.SpawnBest(game, theirs, _ => 0, 2);
		Assert.Equal(before, them.units.Count);
		Player.SpawnBest(game, theirs, u => u.attack, 2);
		Assert.Equal(before + 2, them.units.Count);
		game.unitPrototypes.Clear();
		game.gameDifficulty.ExtraStartUnit1 = 1;
		game.gameDifficulty.NumberOfAIDefensiveStartingUnits = 1;
		Player.SpawnBonusUnits(game, theirs);
		Assert.Equal(before + 2, them.units.Count);
	}

	[Fact]
	public void SeafaringPrefersSpareCoastsAndNeverTakesAnotherSailorsStart() {
		var sites = Enumerable.Range(0, 5).Select(x => new SaveTile { X = x, Y = 0 }).ToList();
		Civilization Sailor(string name) => new(name) { traits = [Civilization.Trait.Seafaring] };
		var playing = new List<Civilization> { new("Human"), Sailor("A"), Sailor("B"), Sailor("C") };
		GameSetup.PreferCoasts(sites, playing, [(0, 0), (2, 0), (4, 0)]);
		Assert.Equal([3, 4, 2, 0, 1], sites.Select(t => t.X));
		GameSetup.PreferCoasts(sites, playing, [(2, 0), (4, 0)]);
		Assert.Equal([3, 4, 2, 0, 1], sites.Select(t => t.X));
	}

	[Fact]
	public void CivilizationsOfOneCultureStartTogether() {
		SaveGame save = new();
		save.Map.tilesWide = 100;
		save.Map.tilesTall = 100;
		save.Map.startingLocations = new[] { (0, 0), (50, 50), (2, 2), (52, 52), (30, 0) }.Select(p => new SaveTile { X = p.Item1, Y = p.Item2 }).ToList();
		Civilization Civ(string name, string culture) => new(name) { cultureGroupKey = culture };
		GameSetup.LinkStarts(save, [Civ("Rome", "A"), Civ("China", "B"), Civ("Greece", "A"), Civ("Japan", "B")]);
		Assert.Equal([(0, 0), (52, 52), (2, 2), (50, 50), (30, 0)], save.Map.startingLocations.Select(t => (t.X, t.Y)));
	}
}
