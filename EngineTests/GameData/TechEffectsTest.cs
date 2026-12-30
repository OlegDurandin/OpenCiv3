using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class TechEffectsTest : IClassFixture<SaveGameFixture> {
	private readonly C7GameData.GameData data;

	public TechEffectsTest(SaveGameFixture fixture) {
		data = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
	}

	private TechEffects Effects(string name, string civilization = "Rome") {
		Tech tech = data.techs.Single(t => t.Name == name);
		return new TechEffects(data, tech, data.Civilizations.Single(c => c.name == civilization));
	}

	[SkippableFact]
	public void GeneratedGameMatchesConquestsResourcesAndAdvances() {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		CheckConquestsRules(QueryCiv3.BiqData.LoadFile(PathUtils.defaultBicPath), data);
	}

	// Compare the raw rules to the playable objects, including the case
	// where the BIQ uses localized names and the generated game uses English.
	internal static void CheckConquestsRules(QueryCiv3.BiqData rules, C7GameData.GameData game) {
		Assert.Equal(rules.Tech.Length, game.techs.Count);
		for (int i = 0; i < rules.Tech.Length; i++) {
			var raw = rules.Tech[i];
			var tech = game.techs[i];
			Assert.Equal(raw.CivilopediaEntry, tech.CivilopediaEntry, ignoreCase: true);
			Assert.Equal(raw.EnablesIrrigationEverywhere, tech.EnablesIrrigationEverywhere);
			Assert.Equal(raw.DoublesWorkerRate, tech.DoublesWorkerRate);
			Assert.Equal(raw.RevealsWorldMap, tech.RevealsWorldMap);
			var parents = new[] { raw.Prerequisite1, raw.Prerequisite2, raw.Prerequisite3, raw.Prerequisite4 };
			Assert.Equal(parents.Where(k => k >= 0).Order(), tech.Prerequisites.Select(t => game.techs.IndexOf(t)).Order());
		}
		foreach (var raw in rules.Prto.Where(p => p.CivilopediaEntry == "PRTO_Modern_Armor")) {
			var armor = game.unitPrototypes.Single(p => p.civilopediaEntry == raw.CivilopediaEntry);
			var inputs = new[] { raw.RequiredResource1, raw.RequiredResource2, raw.RequiredResource3 };
			Assert.Equal(inputs.Where(i => i >= 0).Select(i => rules.Good[i].CivilopediaEntry).Order(),
				armor.requiredResources.Select(r => r.CivilopediaEntry).Order());
		}
		var plant = game.Terraforms.Single(t => t.UIAction == C7Action.UnitPlantForest);
		int required = rules.Tfrm[5].Required;
		Assert.Equal(required < 0 ? null : game.techs[required].id, plant.RequiredTech);
		foreach (var raw in rules.Prto.Where(p => p.PlantForest || p.BuildRoad)) {
			var type = game.unitPrototypes.First(p => p.civilopediaEntry == raw.CivilopediaEntry);
			Assert.Equal(raw.WorkerStrength, type.workerStrength);
			Assert.Equal(raw.PlantForest, type.terraformActions.Contains(plant));
		}
	}

	[Theory]
	[InlineData("Rome", "Legionary")]
	[InlineData("Persia", "Immortals")]
	[InlineData("Germany", "Swordsman")]
	public void IronWorkingShowsOnlyThePlayersUnitAndItsResource(string civ, string unitName) {
		TechEffects effects = Effects("Iron Working", civ);
		UnitPrototype unit = Assert.Single(effects.Units);
		Assert.Equal(unitName, unit.name);
		Resource iron = Assert.Single(effects.Resources);
		Assert.Equal("Iron", iron.Name);
		Assert.Contains(iron, unit.requiredResources);
		Assert.Equal("Construction", Assert.Single(effects.LeadsTo).Name);
	}

	[Fact]
	public void TechnologyListsBuildingsWondersAndObsolescenceSeparately() {
		TechEffects literature = Effects("Literature");
		Assert.Contains(literature.Buildings, b => b.name == "Library" && !b.IsGreatWonder());
		Building wonder = literature.Buildings.Single(b => b.name == "The Great Library");
		Assert.True(wonder.IsGreatWonder());
		Assert.Contains(wonder, Effects("Education").ObsoleteBuildings);
	}

	[Fact]
	public void GovernmentAndWorkerActionsComeFromTheRuleset() {
		Assert.Equal("Republic", Assert.Single(Effects("The Republic").Governments).name);
		TechEffects steam = Effects("Steam Power");
		Terraform railroad = steam.WorkerActions.Single(t => t.Name == "Railroad");
		Assert.Equal("Coal", Assert.Single(steam.Resources).Name);
		Assert.Contains(railroad.RequiredResources, r => r.Name == "Iron");
		Assert.Contains(railroad.RequiredResources, r => r.Name == "Coal");
	}
}
