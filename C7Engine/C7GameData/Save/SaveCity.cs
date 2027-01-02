using System.Collections.Generic;
using System.Linq;

namespace C7GameData.Save {
	public class SaveCityResident {
		public ID citizenType;
		public string nationality;
		public ID city;
		public TileLocation tileWorked;
		public bool resisting;
		public bool woman;
		public CityResident.Mood? importedMood;
	}

	public class SaveCityBuilding {
		public string building;
		public ID builtByPlayer;
		public int year;
		public int totalCulture;

		public SaveCityBuilding() { }

		public SaveCityBuilding(CityBuilding cityBuilding) {
			building = cityBuilding.building.name;
			builtByPlayer = cityBuilding.builtByPlayer.id;
			year = cityBuilding.year;
			totalCulture = cityBuilding.totalCulture;
		}

		public CityBuilding ToCityBuilding(List<Building> buildings, List<Player> players) {
			return new CityBuilding {
				building = buildings.Find(buildingType => buildingType.name == building),
				builtByPlayer = players.Find(player => player.id == builtByPlayer),
				year = year,
				totalCulture = totalCulture,
			};
		}

	}

	public enum ProducibleType { INFLOW, BUILDING, UNIT };

	public record ProductionOrder(ProducibleType Type, string Name) {
		public static ProductionOrder From(IProducible item) => new(item switch {
			Inflow => ProducibleType.INFLOW,
			UnitPrototype => ProducibleType.UNIT,
			Building => ProducibleType.BUILDING,
			_ => throw new System.ArgumentException("Unknown production type", nameof(item))
		}, item.name);
	}

	public class SaveCity : IHasID {
		public ID id { get; set; }
		public ID owner;
		public bool capital;
		public TileLocation location;
		public string producible;
		public ProducibleType producibleType;
		public List<ProductionOrder> productionQueue = [];
		public GovernorFocus governor;
		public TileLocation? rallyPoint;
		public string name;
		public int? foundedTurn;
		public int size;
		public Dictionary<string, int> perPlayerCulture = new();
		public int shieldsStored;
		public int foodStored;
		public int turnsOfUnhappinessDueToPopRushing;
		public int turnsOfUnhappinessDueToDrafting;
		public int unitsDraftedThisTurn;
		public int confusedCitizens;
		public bool celebratingWeLoveTheKingDay;
		public int turnsInCivilDisorder;
		public int? lastConquestTurn;
		public int turnsSafeFromFlips;
		public int? lastSaleTurn;
		public int lastAirliftOutTurn = -1;
		public int lastAirliftInTurn = -1;
		public List<SaveCityResident> residents = new List<SaveCityResident>();
		public List<SaveCityBuilding> buildings = [];
		// By building name, also of buildings the city has lost.
		public Dictionary<string, int> unitProductionTurns = new();

		public SaveCity() { }

		public SaveCity(City city) {
			id = city.id;
			owner = city.owner.id;
			capital = city.capital;
			location = new TileLocation(city.location);
			name = city.name;
			foundedTurn = city.foundedTurn;
			producible = city.itemBeingProduced.name;
			producibleType = ProductionOrder.From(city.itemBeingProduced).Type;
			productionQueue = city.ProductionQueue.Select(ProductionOrder.From).ToList();
			governor = city.Governor;
			if (city.RallyPoint != null)
				rallyPoint = new TileLocation(city.RallyPoint);
			shieldsStored = city.shieldsStored;
			foodStored = city.foodStored;
			turnsOfUnhappinessDueToPopRushing = city.turnsOfUnhappinessDueToPopRushing;
			turnsOfUnhappinessDueToDrafting = city.turnsOfUnhappinessDueToDrafting;
			unitsDraftedThisTurn = city.unitsDraftedThisTurn;
			confusedCitizens = city.confusedCitizens;
			celebratingWeLoveTheKingDay = city.celebratingWeLoveTheKingDay;
			turnsInCivilDisorder = city.turnsInCivilDisorder;
			lastConquestTurn = city.lastConquestTurn;
			turnsSafeFromFlips = city.turnsSafeFromFlips;
			lastSaleTurn = city.lastSaleTurn;
			lastAirliftOutTurn = city.lastAirliftOutTurn;
			lastAirliftInTurn = city.lastAirliftInTurn;
			residents = city.residents.ConvertAll(resident => {
				return new SaveCityResident {
					nationality = resident.nationality?.name,
					city = resident.city.id,
					tileWorked = new TileLocation(resident.tileWorked),
					citizenType = resident.citizenType.Id,
					resisting = resident.isResisting,
					woman = resident.woman,
					importedMood = resident.IsLaborer && resident.hasImportedMood ? resident.mood : null,
				};
			});
			buildings = city.constructed_buildings.ConvertAll(building => new SaveCityBuilding(building));
			foreach ((Building building, int turns) in city.unitProductionTurns)
				if (turns != 0) unitProductionTurns.Add(building.name, turns);

			foreach (KeyValuePair<Player, int> keyValuePair in city.perPlayerCulture) {
				perPlayerCulture.Add(keyValuePair.Key.id.ToString(), keyValuePair.Value);
			}
		}

		public City ToCity(GameMap gameMap,
							List<Player> players,
							List<UnitPrototype> unitPrototypes,
							List<Civilization> civilizations,
							List<Building> buildings,
							List<CitizenType> citizenTypes,
							List<Inflow> inflows) {
			IProducible Resolve(ProducibleType type, string name) => type switch {
				ProducibleType.INFLOW => inflows.Find(i => i.name == name),
				ProducibleType.UNIT => unitPrototypes.Find(u => u.name == name),
				ProducibleType.BUILDING => buildings.Find(b => b.name == name),
				_ => null
			};
			City city = new City{
				id = id,
				location = gameMap.tileAt(location.X, location.Y),
				owner = players.Find(p => p.id == owner),
				name = name,
				foundedTurn = foundedTurn,
				itemBeingProduced = Resolve(producibleType, producible),
				Governor = governor,
				RallyPoint = rallyPoint is TileLocation point ? gameMap.tileAt(point.X, point.Y) : null,
				foodStored = foodStored,
				turnsOfUnhappinessDueToPopRushing = turnsOfUnhappinessDueToPopRushing,
				turnsOfUnhappinessDueToDrafting = turnsOfUnhappinessDueToDrafting,
				unitsDraftedThisTurn = unitsDraftedThisTurn,
				confusedCitizens = confusedCitizens,
				celebratingWeLoveTheKingDay = celebratingWeLoveTheKingDay,
				turnsInCivilDisorder = turnsInCivilDisorder,
				isInCivilDisorder = turnsInCivilDisorder > 0,
				lastConquestTurn = lastConquestTurn,
				turnsSafeFromFlips = turnsSafeFromFlips,
				lastSaleTurn = lastSaleTurn,
				lastAirliftOutTurn = lastAirliftOutTurn,
				lastAirliftInTurn = lastAirliftInTurn,
				capital = capital,
				constructed_buildings = this.buildings.ConvertAll(building => building.ToCityBuilding(buildings, players)),
			};

			city.RestoreOrders(productionQueue.Select(order => Resolve(order.Type, order.Name)));
			city.SetStoredShields(shieldsStored);
			foreach ((string building, int turns) in unitProductionTurns)
				city.unitProductionTurns.Add(buildings.Find(b => b.name == building), turns);

			foreach (KeyValuePair<string, int> keyValuePair in perPlayerCulture) {
				city.perPlayerCulture.Add(players.Find(x => x.id.ToString() == keyValuePair.Key), keyValuePair.Value);
			}

			city.residents = residents.ConvertAll(resident => {
				return new CityResident {
					citizenType = resident.resisting ? citizenTypes.Find(x => x.IsDefaultCitizen)
						: citizenTypes.Find(x => x.Id == resident.citizenType),
					// Cities founded before founding citizens got a nationality saved none.
					nationality = civilizations.Find(civ => civ.name == resident.nationality) ?? city.owner.civilization,
					tileWorked = resident.resisting || resident.tileWorked is { X: -1, Y: -1 }
							? Tile.NONE : gameMap.tileAt(resident.tileWorked.X, resident.tileWorked.Y),
					city = city,
					isResisting = resident.resisting,
					mood = resident.importedMood ?? default,
					hasImportedMood = resident.importedMood.HasValue,
					woman = resident.woman,
				};
			});

			// Fill in the back pointers.
			foreach (CityResident cr in city.residents) {
				if (!cr.IsLaborer) cr.tileWorked = Tile.NONE;
				if (cr.tileWorked != Tile.NONE) cr.tileWorked.personWorkingTile = cr;
			}

			// Scenarios don't specify the citizens of each city, only the city
			// size. So we need to add the appropriate residents here.
			//
			// We wait to assign them to tiles until after tile ownership has
			// been established in SaveGame.cs.
			if (city.residents.Count == 0) {
				CitizenType ct = citizenTypes.Find(x => x.IsDefaultCitizen);
				for (int i = 0; i < size; ++i) {
					CityResident newResident = new() {
						citizenType = ct,
						nationality = city.owner.civilization,
						city = city
					};
					city.residents.Add(newResident);
				}
			}

			return city;
		}
	}
}
