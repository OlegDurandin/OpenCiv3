using System.Linq;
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
