using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// The Demographics screen (F11): thirteen measures of a nation with its rank
// in the world, and the five best cities.
//
// What each measure counts was worked out by players:
// https://civfanatics.com/civ3/strategy/game-mechanics/how-the-demographics-works/
// (Bamspeedy).
public static class Demographics {
	public enum Measure {
		ApprovalRating,
		Population,
		GrossNationalProduct,
		ManufacturedGoods,
		LandArea,
		Literacy,
		Disease,
		Pollution,
		LifeExpectancy,
		FamilySize,
		MilitaryService,
		AnnualIncome,
		Productivity,
	}

	public record Entry(Measure Measure, double Value, int Rank);

	public static List<Entry> For(GameData gameData, Player player) {
		List<Player> nations = gameData.players.Where(p => !p.isBarbarians && !p.defeated).ToList();
		// One pass over the map serves every nation.
		ILookup<Player, Tile> land = gameData.map.tiles.Where(t => t.OwningPlayer() != null).ToLookup(t => t.OwningPlayer());

		List<Entry> result = new();
		foreach (Measure measure in Enum.GetValues<Measure>()) {
			double ours = ValueOf(gameData, player, measure, land[player]);
			// Nations with equal values share a rank.
			int better = nations.Where(p => p != player)
				.Count(p => Beats(measure, ValueOf(gameData, p, measure, land[p]), ours));
			result.Add(new Entry(measure, ours, better + 1));
		}
		return result;
	}

	// Sickness and pollution are the only measures where less is better.
	private static bool Beats(Measure measure, double theirs, double ours) =>
		measure is Measure.Disease or Measure.Pollution ? theirs < ours : theirs > ours;

	private static double ValueOf(GameData gameData, Player player, Measure measure, IEnumerable<Tile> territory) {
		List<City> cities = player.cities;
		int citizens = cities.Sum(c => c.residents.Count);
		switch (measure) {
			case Measure.ApprovalRating:
				return Percent(cities.Sum(c => c.residents.Count(r => r.citizenType.IsDefaultCitizen
					&& !r.isResisting && r.mood == CityResident.Mood.Happy)), citizens);
			case Measure.Population:
				return cities.Sum(c => People(c.residents.Count));
			case Measure.GrossNationalProduct:
				return cities.Sum(GrossCommerce);
			case Measure.ManufacturedGoods:
				return cities.Sum(c => c.CurrentProductionYield().useful);
			case Measure.LandArea:
				// The sea inside our borders counts too.
				return territory.Count() * 100;
			case Measure.Literacy:
				return Literacy(gameData, player, citizens);
			case Measure.Disease:
				return Percent(territory.Count(t => TropicalDisease.Threatens(player, t)), territory.Count());
			case Measure.Pollution:
				return territory.Count(t => t.HasPollution());
			case Measure.LifeExpectancy:
				return Math.Clamp(ShareServed(gameData, player, citizens,
					b => b.doublesCityGrowthRate || b.allowsCitySize2 || b.allowsCitySize3), 20, 99);
			case Measure.FamilySize:
				return cities.Count == 0 ? 1 : Math.Max(1, cities.Average(c => c.FoodGrowthPerTurn()) / 2);
			case Measure.MilitaryService:
				return citizens == 0 ? 0
					: 10.0 * player.units.Count(u => u.unitType.attack > 0 || u.unitType.defense > 0) / citizens;
			case Measure.AnnualIncome:
				return Math.Max(1, ConnectedResources(gameData, player)) + (HasTradeRoute(gameData, player) ? 1 : 0);
			case Measure.Productivity:
				return cities.Sum(c => {
					CommerceBreakdown commerce = c.CurrentCommerceYieldRaw();
					return commerce.taxes + commerce.beakers + commerce.happiness
						+ c.CurrentProductionYield().useful + Math.Max(0, c.FoodGrowthPerTurn());
				});
			default:
				throw new ArgumentOutOfRangeException(nameof(measure));
		}
	}

	// The number of people the city screen shows: 10,000 for the first
	// citizen, 20,000 more for the second and so on.
	public static int People(int size) => size * (size + 1) / 2 * 10000;

	private static double Percent(double part, double whole) => whole <= 0 ? 0 : 100 * part / whole;

	private static int GrossCommerce(City city) =>
		city.location.CommerceYield(city).yield
		+ city.residents.Where(r => r.tileWorked != Tile.NONE).Sum(r => r.tileWorked.CommerceYield(city).yield);

	// The share of citizens living with such buildings, each kind of building
	// (library, university, research lab) giving an equal part of the whole.
	private static double ShareServed(GameData gameData, Player player, int citizens, Func<Building, bool> serves) {
		List<Building> kinds = gameData.Buildings.Where(b => !b.IsGreatWonder() && !b.isSmallWonder && serves(b)).ToList();
		if (kinds.Count == 0) return 0;
		double served = player.cities.Sum(c =>
			(double)c.residents.Count * c.constructed_buildings.Count(b => kinds.Contains(b.building)) / kinds.Count);
		return Percent(served, citizens);
	}

	// Great wonders of science make their city fully literate; the Apollo
	// Program and the Intelligence Agency count for half of that. Copernicus'
	// Observatory does nothing. Players tested it wonder by wonder, there is
	// no flag for it, so scenarios with wonders of their own get none.
	private static readonly HashSet<string> LiterateWonders = [
		"BLDG_Great_Library", "BLDG_Great_University", "BLDG_SETI_Program",
		"BLDG_Theory_of_Evolution", "BLDG_Cure_for_Cancer", "BLDG_Internet",
	];
	private static readonly HashSet<string> HalfLiterateWonders = ["BLDG_Apollo_Project", "BLDG_Intelligence_Center"];
	private const string LiteratureTech = "TECH_Literature";
	private const double LiteratureBonus = 3;

	// Ours: a city can't be more than fully literate, nor a nation.
	private static double Literacy(GameData gameData, Player player, int citizens) {
		List<Building> kinds = gameData.Buildings.Where(b => !b.IsGreatWonder() && !b.isSmallWonder && b.researchBonus > 0).ToList();
		double literate = player.cities.Sum(c => {
			// An obsolete Great Library still counts.
			double share = c.constructed_buildings.Sum(b => LiterateWonders.Contains(b.building.civilopediaEntry) ? 1
				: HalfLiterateWonders.Contains(b.building.civilopediaEntry) ? 0.5
				: kinds.Contains(b.building) ? 1.0 / kinds.Count : 0);
			return c.residents.Count * Math.Min(1, share);
		});
		bool literature = gameData.techs.Any(t => t.CivilopediaEntry == LiteratureTech && player.HasTech(t.id));
		return citizens == 0 ? 0 : Math.Min(100, Percent(literate, citizens) + (literature ? LiteratureBonus : 0));
	}

	private static City Capital(Player player) => player.cities.Find(c => c.IsCapital()) ?? player.cities.FirstOrDefault();

	private static int ConnectedResources(GameData gameData, Player player) {
		City capital = Capital(player);
		return capital == null ? 0 : capital.GetLuxuries(gameData).Count + capital.GetStrategicResources(gameData).Count;
	}

	private static bool HasTradeRoute(GameData gameData, Player player) =>
		Capital(player) != null && gameData.GetKnownRivals(player)
			.Any(r => Capital(r) != null && gameData.GetTradeNetwork().CapitalsConnected(player, r));

	// Ours: nobody has worked out how Civ3 chooses its top five. Most players
	// say culture (CivFanatics 30833, 185450, 355471); size decides a tie.
	public static List<City> TopCities(GameData gameData, int count = 5) =>
		gameData.cities.Where(c => c.owner is { isBarbarians: false })
			.OrderByDescending(c => c.GetCulture())
			.ThenByDescending(c => c.residents.Count)
			.ThenBy(c => c.name, StringComparer.Ordinal)
			.Take(count).ToList();

	// The graph measures each type relative to the strongest units actually
	// fielded in its domain. All leaders must use the same end-of-turn roster.
	internal sealed class PowerTable {
		private readonly GameData game;
		private readonly int[] attack = [1, 1, 1];
		private readonly int[] defense = [1, 1, 1];
		private readonly int[] bombard = [1, 1, 1];

		private static int Domain(UnitPrototype type) => type.IsLandUnit() ? 0 : type.IsSeaUnit() ? 1 : 2;

		public PowerTable(GameData game) {
			this.game = game;
			foreach (var player in game.players) {
				if (player.defeated || player.isBarbarians || !player.isIncludedInGame) continue;
				foreach (var unit in player.units) {
					var type = unit.unitType;
					int domain = Domain(type);
					attack[domain] = Math.Max(attack[domain], type.attack);
					defense[domain] = Math.Max(defense[domain], type.defense);
					bombard[domain] = Math.Max(bombard[domain], type.bombard);
				}
			}
		}

		internal int UnitValue(UnitPrototype type) {
			int domain = Domain(type);
			return 40 * type.attack / attack[domain] + 40 * type.defense / defense[domain]
				+ 20 * type.bombard / bombard[domain] + (type.nuclearWeapon ? 100 : 0);
		}

		public int For(Player player) {
			if (player.defeated || player.isBarbarians || !player.isIncludedInGame) return 0;
			int cities = player.cities.Count;
			long power = 1 + cities * (200L + 10L * player.knownTechs.Count) + player.gold / (cities + 1);
			foreach (var city in player.cities) {
				power += city.GetCulturePerTurn();
				// Count each kind once per connected city, regardless of stock.
				foreach (var resource in game.GetTradeNetwork().GetResourcesAvailableToCity(player, city).Keys)
					power += resource.Category switch {
						ResourceCategory.STRATEGIC => 20,
						ResourceCategory.LUXURY => 10,
						_ => 0
					};
			}
			foreach (var unit in player.units) power += UnitValue(unit.unitType);
			return (int)Math.Clamp(power, 0, int.MaxValue);
		}
	}

	public static int Power(Player player) => new PowerTable(EngineStorage.gameData).For(player);
}
