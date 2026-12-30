using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;
using C7Engine;
using C7Engine.Lua;
using C7Engine.AI;

namespace C7GameData;

public class Terraform {
	public struct ScriptContext(Player player, Tile tile, Terraform terraform) {
		public Player player = player;
		public Tile tile = tile;
		public Terraform terraform = terraform;

		// Net changes for development orders, after government and city effects.
		public int foodChange, shieldChange, commerceChange, foodSurplus;
		public bool worked, canGrow;
		public GovernorFocus focus;
	}

	public ID Id;
	public string Name;
	public string CivilopediaEntry;
	public int TurnsToComplete;
	public ID RequiredTech;

	public List<Resource> RequiredResources = [];

	public TerrainImprovement Improvement;

	private Action<ScriptContext> Effect;
	private List<Func<ScriptContext, bool>> ActionValidators = [];
	private Func<ScriptContext, int> AIScore;

	public readonly MapUnit.AnimatedAction? Animation;

	// Key of the UI action associated with the Terraform
	public readonly string UIAction;

	// Path to the texture definition in the texture config
	public readonly string ButtonTexture;

	private SaveTerraform dataSource;

	public Terraform(SaveTerraform saveTerraform, GameData gameData) {
		Id = saveTerraform.Id;
		Name = saveTerraform.Name;
		CivilopediaEntry = saveTerraform.CivilopediaEntry;
		TurnsToComplete = saveTerraform.TurnsToComplete;
		RequiredTech = saveTerraform.RequiredTech;
		Animation = saveTerraform.Animation;
		UIAction = saveTerraform.UIAction;
		ButtonTexture = saveTerraform.ButtonTexture;
		dataSource = saveTerraform;
		RequiredResources = saveTerraform.RequiredResources.ConvertAll(resKey => gameData.Resources.Find(res => res.Key == resKey));

		if (saveTerraform.Improvement != null)
			Improvement = gameData.terrainImprovements.Find(ti => ti.key == saveTerraform.Improvement);

		SetRules(gameData.luaBehaviorEngine);
	}

	public string ToString() {
		return Name;
	}

	private void SetRules(BehaviorEngine engine) {
		foreach (string functionPath in dataSource.Effects) {
			Effect += engine.ImportFunc<Action<ScriptContext>>(functionPath);
		}

		foreach (string functionPath in dataSource.Validators) {
			ActionValidators.Add(engine.ImportFunc<Func<ScriptContext, bool>>(functionPath));
		}

		AIScore = engine.ImportFunc<Func<ScriptContext, int>>(dataSource.AIScore);
	}

	public bool MeetsRequirements(Player player, Tile tile) {
		if (!player.HasTech(RequiredTech) || (Improvement != null && !tile.overlays.CanAdd(tile, Improvement)))
			return false;

		bool hasResources = RequiredResources.All(
			res => EngineStorage.gameData.GetTradeNetwork().HasTradeAccess(tile, player, res)
		);

		if (this.BuildsFortification() && !tile.overlayTerrainType.allowForts) {
			return false;
		}
		if (this.BuildsAirfield() && !Airfields.CanBuildOn(player, tile)) {
			return false;
		}
		if (this.BuildsInstallation() && !Installations.CanBuildOn(this, player, tile)) {
			return false;
		}

		return hasResources && ActionValidators.All(func => func(new(player, tile, this)));
	}

	public void OnComplete(Player player, Tile tile) {
		Effect?.Invoke(new(player, tile, this));

		if (Improvement != null) {
			if (!tile.overlays.CanAdd(tile, Improvement))
				throw new InvalidOperationException($"Cannot add {Improvement.key} to the tile {tile}");
			tile.overlays.Add(Improvement);

			// A single road can be the first connection for two towns.
			if (Improvement.layer == TerrainImprovement.Layer.Roads) {
				foreach (var cityTile in tile.neighbors.Values.Where(t => t.HasCity())) {
					if (MeetsRequirements(cityTile.cityAtTile.owner, cityTile))
						cityTile.overlays.Add(Improvement);
				}
			}
		}

		if (Improvement != null || UIAction == C7Action.UnitPlantForest) {
			// Planting can remove a mine or irrigation from a visible tile.
			EngineStorage.ReadGameData(data => {
				foreach (Player dataPlayer in data.players.Where(dataPlayer => dataPlayer.tileKnowledge.activeTiles.Contains(tile))) {
					dataPlayer.tileKnowledge.TileSeen(tile);
				}
			});
		}
	}

	public readonly record struct TileOutput(int Food, int Shields, int Commerce);
	public readonly record struct YieldPreview(TileOutput Before, TileOutput After, TerrainType Terrain);

	// Show the square's output at current rates, not a projected city budget.
	// Never run completion scripts here: they can award shields, update fog
	// of war, or mutate the trade network even when passed a copied tile.
	public YieldPreview? PreviewYields(Player player, Tile tile) {
		if (Improvement == null && dataSource.Effects.Count == 0) return null;
		Tile preview = tile.PreviewImprovement(Improvement);
		foreach (string effect in dataSource.Effects) {
			switch (effect) {
				case "terraforms.effects.plant_forest":
					preview.PlantForest();
					break;
				case "terraforms.effects.clear_forest":
				case "terraforms.effects.clear_wetlands":
					preview.ClearTerrainOverlay();
					break;
				case "terraforms.effects.clear_damage":
					var pollution = preview.overlays.GetImprovements().FirstOrDefault(i => i.key == Tile.TileOverlays.POLLUTION);
					if (pollution != null) preview.overlays.terrainImprovementByLayer.Remove(pollution.layer);
					break;
				default:
					return null; // No prediction for unknown scenario scripts.
			}
		}

		var city = tile.cityAtTile ?? tile.personWorkingTile?.city ?? tile.owningCity;
		TileOutput Output(Tile t) => city?.owner == player
			? new(t.FoodYield(city).yield, t.ProductionYield(city).yield, t.CommerceYield(city).yield)
			: new(t.FoodYield(player).yield, t.ProductionYield(player).yield, t.CommerceYield(player).yield);
		return new YieldPreview(Output(tile), Output(preview), preview.overlayTerrainType);
	}

	public int CalculateAIScore(Player player, Tile tile) {
		ScriptContext context = new(player, tile, this);
		if (Improvement?.layer == TerrainImprovement.Layer.ResourceDevelopment) {
			// A neighbouring city can be working this square instead of the
			// one that owns the land.
			City city = tile.personWorkingTile?.city ?? tile.owningCity;
			if (city?.owner != player)
				return 0;
			// Don't undo existing improvements, especially the human's
			// choices. Only allow an AI to recover food on a worked square.
			bool replacing = tile.overlays.GetReplacementTarget(this) != null;
			context.worked = tile.personWorkingTile != null;
			if (replacing && (player.isHuman || !context.worked || Improvement.GetYieldBonus(tile.overlayTerrainType, Tile.YieldType.Food) <= 0))
				return 0;
			context.foodSurplus = city.FoodGrowthPerTurn();
			if (replacing && context.foodSurplus >= 0)
				return 0;
			var preview = tile.PreviewImprovement(Improvement);
			context.foodChange = preview.FoodYield(city).yield - tile.FoodYield(city).yield;
			if (replacing && context.foodChange <= 0)
				return 0;
			context.shieldChange = preview.ProductionYield(city).yield - tile.ProductionYield(city).yield;
			context.commerceChange = preview.CommerceYield(city).yield - tile.CommerceYield(city).yield;
			context.canGrow = city.CanGrowPopulationBy(1, EngineStorage.gameData);
			context.focus = city.Governor;
			// Give the ruleset the same priorities as the citizens who
			// work this field. Do not write a governor order.
			if (!player.isHuman && context.worked && city.Governor == GovernorFocus.Manual)
				context.focus = DomesticAI.RoleFor(city) switch {
					CityRole.Growth => GovernorFocus.Growth,
					CityRole.Production => GovernorFocus.Production,
					CityRole.Trade or CityRole.Research => GovernorFocus.Commerce,
					_ => city.Governor
				};
		}
		return AIScore(context);
	}

	public SaveTerraform ToSaveTerraform() {
		return dataSource;
	}

	// Civ3's Clear Damage, which the Shift-D order repeats.
	public bool CleansPollution() => UIAction == C7Action.UnitClearDamage;

	public bool ProvidesRoad() {
		if (Improvement == null) return false;

		return Improvement.layer == TerrainImprovement.Layer.Roads && Improvement.upgradesFrom == null;
	}
}
