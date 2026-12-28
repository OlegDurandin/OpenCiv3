using System;
using System.Linq;
using C7Engine;

namespace C7GameData;

public partial class Tile {
	public enum YieldType {
		Commerce,
		Food,
		Production
	}

	public class Yield {
		public readonly Tile tile;
		public readonly YieldType type;
		public int penalty = 0;
		public int bonus = 0;
		public readonly int baseYield = 0;
		public int yield { get => baseYield + bonus - penalty; }

		public static Yield CalculateForCity(Tile tile, int yield, YieldType type, City city, Government government = null, Building additional = null) {
			var result = new Yield(tile, yield, type).ApplyTerrainImprovementModifiers(tile);
			foreach (var building in city.ActiveBuildings(government, additional))
				building.tileModifier?.Invoke(result);
			(government ?? city.owner.government).tileModifier?.Invoke(result);
			return result;
		}

		public static Yield CalculateForPlayer(Tile tile, int yield, YieldType type, Player player) {
			return new Yield(tile, yield, type)
				.ApplyTerrainImprovementModifiers(tile)
				.ApplyPlayerModifiers(player);
		}

		public Yield(Tile tile, int baseYield, YieldType type) {
			this.tile = tile;
			this.baseYield = baseYield;
			this.type = type;
		}

		private Yield ApplyPlayerModifiers(Player player) {
			player.government.tileModifier?.Invoke(this);
			return this;
		}

		private Yield ApplyTerrainImprovementModifiers(Tile tile) {
			if (tile.overlays.terrainImprovementByLayer.Count == 0) return this;
			tile.overlays.GetImprovements().ToList().ForEach(ti => ti.tileModifier?.Invoke(this));
			return this;
		}
	}

	//Convenience method for printing the yield
	public string YieldString(Player player) {
		return $"{this.FoodYield(player).yield}/{this.ProductionYield(player).yield}/{this.CommerceYield(player).yield}";
	}

	// Food yield
	private int BaseFoodYield(Player player) {
		if (this.HasPollution()) return 0;
		int yield = overlayTerrainType.baseFoodProduction;
		if (isFreshWater && IsWater())
			yield++;
		if (overlayTerrainType.Key == "desert" && HasIrrigation() && player.IsAgricultural())
			yield++;
		if (this.Resource != Resource.NONE && player.KnowsAboutResource(Resource)) {
			yield += this.Resource.FoodBonus;
		}

		if (this.HasCity()) {
			// All city centers have a food yield of 2, regardless of bonus
			// food. See https://wiki.civforum.de/wiki/Stadtfeldertrag_(Civ3).
			// Agricultural civilizations get 3 food in city center.
			// The third food is lost to despotism penalty unless city is placed on fresh water source.
			yield = player.IsAgricultural() ? 3 : 2;
		}

		yield += this.overlays.GetBaseYieldBonus(YieldType.Food);

		if (this.HasCraters())
			yield--;

		return yield;
	}
	public Yield FoodYield(Player player) {
		int yield = BaseFoodYield(player);
		return Yield.CalculateForPlayer(this, yield, YieldType.Food, player);
	}
	internal int FoodWithBuilding(City city, Building additional) =>
		Yield.CalculateForCity(this, BaseFoodYield(city.owner), YieldType.Food, city, additional: additional).yield;

	internal int FoodUnderGovernment(City city, Government government) =>
		Yield.CalculateForCity(this, BaseFoodYield(city.owner), YieldType.Food, city, government).yield;

	public Yield FoodYield(City city) {
		int yield = BaseFoodYield(city.owner);
		return Yield.CalculateForCity(this, yield, YieldType.Food, city);
	}

	// Production yield
	private int BaseProductionYield(Player player) {
		if (this.HasPollution()) return 0;
		int yield = overlayTerrainType.baseShieldProduction;
		if (overlayTerrainType.Key == "grassland" && this.isBonusShield) {
			yield++;
		}

		int resourceShields = Resource != Resource.NONE && player.KnowsAboutResource(Resource)
			? Resource.ShieldsBonus : 0;
		yield += resourceShields;
		if (HasCity()) {
			// The town's guaranteed shield is a floor on the site's output,
			// including known resources. Apply the growth bonus before the floor.
			int size = cityAtTile.residents.Count;
			Rules rules = EngineStorage.gameData.rules;
			if (size > rules.MaximumLevel2CitySize)
				yield = (cityAtTile.owner.IsIndustrious() ? 4 : 3) + resourceShields;
			else
				yield = Math.Max(1, yield + (size > rules.MaximumLevel1CitySize ? 1 : 0));
		}

		yield += this.overlays.GetBaseYieldBonus(YieldType.Production);

		return yield;
	}
	public Yield ProductionYield(Player player) {
		int yield = BaseProductionYield(player);
		// Civilopedia: during a golden age, tiles that already produce at least one
		// shield (or commerce) produce one more.
		if (player.IsInGA && yield >= 1) {
			yield += EngineStorage.gameData.rules.GoldenAgeBonuses.Shields;
		}

		return Yield.CalculateForPlayer(this, yield, YieldType.Production, player);
	}
	public Yield ProductionYield(City city) => ProductionYield(city, city.itemBeingProduced);

	internal Yield ProductionYield(City city, IProducible project) {
		int yield = BaseProductionYield(city.owner);
		if (city.owner.IsInGA && yield >= 1) {
			yield += EngineStorage.gameData.rules.GoldenAgeBonuses.Shields;
		}

		var output = Yield.CalculateForCity(this, yield, YieldType.Production, city);
		if (city.owner.mobilized && output.yield > 0 && project is UnitPrototype { ReceivesMobilizationBonus: true })
			output.bonus++;
		return output;
	}

	// Commerce yield
	private int BaseCommerceYield(Player player) {
		if (this.HasPollution()) return 0;
		int yield = overlayTerrainType.baseCommerceProduction;
		if (this.Resource != Resource.NONE && player.KnowsAboutResource(Resource)) {
			yield += this.Resource.CommerceBonus;
		}

		bool borderRiver = this.BordersRiver();

		if (borderRiver) {
			yield += 1;
		}

		// See https://wiki.civforum.de/wiki/Stadtfeldertrag_(Civ3)
		// TODO: Consider making these values moddable via Lua
		if (HasCity()) {
			int regularCityYield;
			bool isCommercial = player.IsCommercial();
			if (cityAtTile.residents.Count <= EngineStorage.gameData.rules.MaximumLevel1CitySize) {
				regularCityYield = 1;
			} else if (cityAtTile.residents.Count <= EngineStorage.gameData.rules.MaximumLevel2CitySize) {
				regularCityYield = 2;
				if (isCommercial)
					regularCityYield += 2;
			} else {
				regularCityYield = 3;
				if (isCommercial)
					regularCityYield += 3;
			}
			if (borderRiver) {
				regularCityYield += 1;
			}
			if (this.Resource != Resource.NONE && player.KnowsAboutResource(Resource)) {
				regularCityYield += this.Resource.CommerceBonus;
			}

			int capitalCityYield = 0;
			if (cityAtTile.owner.HasCapitalTrade(cityAtTile)) {
				capitalCityYield = 4;
			}

			yield = Math.Max(regularCityYield, capitalCityYield);

			// Handle coastal cities + seafaring trait, applies AFTER 4 commerce floor for capitals
			if (player.IsSeafaring() && NeighborsOcean()) {
				yield += 1;
			}
		}

		yield += this.overlays.GetBaseYieldBonus(YieldType.Commerce);
		// Like shields, only tiles that already produce commerce get the golden age bonus.
		if (player.IsInGA && yield >= 1) {
			yield += EngineStorage.gameData.rules.GoldenAgeBonuses.Commerce;
		}

		return yield;
	}
	public Yield CommerceYield(Player player) {
		int yield = BaseCommerceYield(player);

		return Yield.CalculateForPlayer(this, yield, YieldType.Commerce, player);
	}
	public Yield CommerceYield(City city) => CommerceYield(city, city.owner.government);

	internal Yield CommerceYield(City city, Government government) {
		int yield = BaseCommerceYield(city.owner);

		Yield result = Yield.CalculateForCity(this, yield, YieldType.Commerce, city, government);
		// The Colossus: one more on each square that already makes some.
		if (result.yield >= 1 && WonderEffects.IncreasesTileTrade(city, government)) {
			result.bonus += 1;
		}
		return result;
	}
}
