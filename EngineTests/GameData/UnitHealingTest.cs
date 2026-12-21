using C7Engine;
using C7GameData;
using C7GameData.Save;
using Xunit;

namespace EngineTests.GameData;

public class UnitHealingTest {
	private const int FRIENDLY_FIELD = 1;
	private const int NEUTRAL_FIELD = 2;
	private const int HOSTILE_FIELD = 0;
	private const int CITY = 3;

	private readonly Player us = new() { civilization = new Civilization("Us") };
	private readonly Player them = new() { civilization = new Civilization("Them") };

	public UnitHealingTest() {
		EngineStorage.InitializeGameDataForTests(new C7GameData.GameData() {
			gameDifficulty = new Difficulty(),
			healRateInFriendlyField = FRIENDLY_FIELD,
			healRateInNeutralField = NEUTRAL_FIELD,
			healRateInHostileField = HOSTILE_FIELD,
			healRateInCity = CITY,
		});
	}

	private MapUnit MakeUnit(string category) {
		UnitPrototype proto = new() { name = category + " unit" };
		proto.categories.Add(category);
		return new MapUnit(ID.None("unit")) {
			owner = us,
			nationality = us.civilization,
			unitType = proto,
			experienceLevel = new ExperienceLevel("regular", "Regular", baseHitPoints: 3, retreatChance: 0, promotionChance: 0),
		};
	}

	private static Tile TileOwnedBy(Player player) {
		Tile tile = new(ID.None("tile"));
		if (player != null) {
			Tile cityTile = new(ID.None("city-tile"));
			tile.owningCity = new City(cityTile, player, "Border City", ID.None("city"));
		}
		return tile;
	}

	private static Tile CityTile(Player owner, params SaveBuilding.Flag[] buildingFlags) {
		Tile tile = new(ID.None("tile"));
		City city = new(tile, owner, "Test City", ID.None("city"));
		tile.cityAtTile = city;
		owner.cities.Add(city);
		if (buildingFlags.Length > 0) {
			SaveBuilding save = new() { name = "Test Building" };
			foreach (SaveBuilding.Flag flag in buildingFlags) {
				save.flags.Add(flag);
			}
			city.AddBuilding(new Building(save, EngineStorage.gameData));
		}
		return tile;
	}

	[Fact]
	public void HealsAtFieldRatesByTerritory() {
		MapUnit unit = MakeUnit("Land");

		Assert.Equal(NEUTRAL_FIELD, unit.HealRateAt(TileOwnedBy(null)));
		Assert.Equal(FRIENDLY_FIELD, unit.HealRateAt(TileOwnedBy(us)));
		Assert.Equal(HOSTILE_FIELD, unit.HealRateAt(TileOwnedBy(them)));
	}

	[Fact]
	public void HealsInForeignTerritoryWithBattlefieldMedicine() {
		Tile wonderCity = CityTile(us);
		SaveBuilding medicine = new() { name = "Battlefield Medicine" };
		medicine.wonderFlags.Add(SaveBuilding.WonderFlag.AllowsEnemyTerritoryHealing);
		wonderCity.cityAtTile.AddBuilding(new Building(medicine, EngineStorage.gameData));

		Assert.Equal(NEUTRAL_FIELD, MakeUnit("Land").HealRateAt(TileOwnedBy(them)));
	}

	[Fact]
	public void HealsAtCityRateInCityWithoutRepairBuilding() {
		Assert.Equal(CITY, MakeUnit("Land").HealRateAt(CityTile(us)));
	}

	[Fact]
	public void BarracksFullyRepairsGroundUnitsOnly() {
		Tile barracksCity = CityTile(us, SaveBuilding.Flag.VeteranGroundUnits);
		MapUnit landUnit = MakeUnit("Land");

		Assert.Equal(landUnit.maxHitPoints, landUnit.HealRateAt(barracksCity));
		Assert.Equal(CITY, MakeUnit("Sea").HealRateAt(barracksCity));
	}

	[Fact]
	public void HarborFullyRepairsShips() {
		MapUnit ship = MakeUnit("Sea");

		Assert.Equal(ship.maxHitPoints, ship.HealRateAt(CityTile(us, SaveBuilding.Flag.VeteranSeaUnits)));
	}

	[Fact]
	public void ShipsDoNotHealOutsideCities() {
		Assert.Equal(0, MakeUnit("Sea").HealRateAt(TileOwnedBy(us)));
	}
}
