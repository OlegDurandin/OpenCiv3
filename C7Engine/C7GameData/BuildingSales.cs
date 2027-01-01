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
// The price is the building's cost to its owner, with the discount of its
// traits, divided by the shields a gold piece is worth in Wealth. Recycled
// shields are a quarter of that cost and never exceed what the current
// project needs (Civ3Conquests.exe 0x4b3380, 0x4b33d0, 0x4b3490).
//
// Ours: a building the city's current project needs can't be sold either.
public static class BuildingSales {
	private static readonly ILogger log = Log.ForContext(typeof(BuildingSales));
	private const int RecycledPart = 4;

	public enum Refusal { None, NotOurs, NotForSale, Needed, AlreadySold }

	public static Refusal WhyNot(GameData gameData, Player player, City city, Building building) {
		if (city?.owner != player || !city.constructed_buildings.Any(b => b.building == building)) return Refusal.NotOurs;
		if (!IsSaleable(building)) return Refusal.NotForSale;
		if (Needs(city.itemBeingProduced as Building, building)
				|| city.constructed_buildings.Any(b => Needs(b.building, building))) return Refusal.Needed;
		return city.lastSaleTurn == gameData.turn ? Refusal.AlreadySold : Refusal.None;
	}

	private static bool Needs(Building other, Building building) =>
		other != null && other.requiredBuilding == building && other.numberOfRequiredBuildings <= 1;

	internal static bool IsSaleable(Building building) =>
		!building.IsGreatWonder() && !building.isSmallWonder && !building.isCenterOfEmpire && building.spaceshipPart == null
			&& !building.allowsCitySize2 && !building.allowsCitySize3;

	public static int Price(Player owner, Building building) =>
		owner.ShieldCost(building) / Math.Max(1, owner.rules.ShieldCostPerGold);

	public static int RecycledShields(GameData gameData, City city, Building building) =>
		city.TakesDisbandShields() && gameData.techs.Any(t => t.EnablesRecycling && city.owner.HasTech(t.id))
			? city.owner.ShieldCost(building) / RecycledPart : 0;

	public static bool Sell(GameData gameData, Player player, City city, Building building) {
		if (WhyNot(gameData, player, city, building) != Refusal.None) return false;
		var (gold, shields) = Liquidate(gameData, city, building);
		city.lastSaleTurn = gameData.turn;
		log.Information($"{player} sold {building.name} in {city.name} for {gold} gold and {shields} shields");
		return true;
	}

	// A new power plant sells the one it replaces (Civ3Conquests.exe 0x4acfd0).
	internal static void SellReplacedBy(GameData gameData, City city, Building replacement) {
		if (!replacement.replacesOtherBuildings) return;
		foreach (Building old in city.constructed_buildings.Select(cb => cb.building)
				.Where(b => b != replacement && b.replacesOtherBuildings && IsSaleable(b)).ToList())
			Liquidate(gameData, city, old);
	}

	// Turns the building into money, however the sale came about.
	internal static (int gold, int shields) Liquidate(GameData gameData, City city, Building building) {
		int gold = Price(city.owner, building);
		int shields = RecycledShields(gameData, city, building);
		city.RemoveBuilding(city.constructed_buildings.First(b => b.building == building));
		city.owner.gold += gold;
		if (shields > 0)
			city.SetStoredShields(Math.Min(city.shieldsStored + shields, city.owner.ShieldCost(city.itemBeingProduced)));
		city.RecalculateCitizenMoods(gameData);
		return (gold, shields);
	}
}
