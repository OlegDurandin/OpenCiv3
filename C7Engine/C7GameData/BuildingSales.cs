using System;
using System.Linq;
using C7Engine;
using Serilog;

namespace C7GameData;

// Selling a city's buildings for gold.
//
// Sources: the game asks "Sell this improvement for $NUM0 gold and $NUM1
// shields?" (script.txt, IMPROVEMENT_SCRAP), and the Civilopedia says of
// Recycling that 25% of the shields come back too. Players report that a
// city sells one building a turn, that aqueducts, hospitals, wonders and
// what a wonder merely grants can't be sold, nor a building another one
// needs (Apolyton 86247, GOG "Can't sell city improvements").
//
// Ours: the price, a quarter of the shield cost - no source agrees on one;
// a building the city's current project needs can't be sold either; the
// shields are lost where the project can't take a disbanded unit's shields.
public static class BuildingSales {
	private static readonly ILogger log = Log.ForContext(typeof(BuildingSales));
	private const double PriceShare = 0.25;
	private const double RecycledShare = 0.25;

	public enum Refusal { None, NotOurs, NotForSale, Needed, AlreadySold }

	public static Refusal WhyNot(GameData gameData, Player player, City city, Building building) {
		if (city?.owner != player || !city.constructed_buildings.Any(b => b.building == building)) return Refusal.NotOurs;
		if (building.IsGreatWonder() || building.isSmallWonder || building.isCenterOfEmpire || building.spaceshipPart != null
				|| building.allowsCitySize2 || building.allowsCitySize3) return Refusal.NotForSale;
		if (Needs(city.itemBeingProduced as Building, building)
				|| city.constructed_buildings.Any(b => Needs(b.building, building))) return Refusal.Needed;
		return city.lastSaleTurn == gameData.turn ? Refusal.AlreadySold : Refusal.None;
	}

	private static bool Needs(Building other, Building building) =>
		other != null && other.requiredBuilding == building && other.numberOfRequiredBuildings <= 1;

	public static int Price(GameData gameData, Building building) =>
		(int)(gameData.rules.ProductionCost(building.shieldCost) * PriceShare);

	public static int RecycledShields(GameData gameData, City city, Building building) =>
		city.TakesDisbandShields() && gameData.techs.Any(t => t.EnablesRecycling && city.owner.HasTech(t.id))
			? (int)(gameData.rules.ProductionCost(building.shieldCost) * RecycledShare) : 0;

	public static bool Sell(GameData gameData, Player player, City city, Building building) {
		if (WhyNot(gameData, player, city, building) != Refusal.None) return false;
		int gold = Price(gameData, building);
		int shields = RecycledShields(gameData, city, building);
		city.RemoveBuilding(city.constructed_buildings.First(b => b.building == building));
		city.lastSaleTurn = gameData.turn;
		player.gold += gold;
		city.SetStoredShields(shields, add: true);
		city.RecalculateCitizenMoods(gameData);
		log.Information($"{player} sold {building.name} in {city.name} for {gold} gold and {shields} shields");
		return true;
	}
}
