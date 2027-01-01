using System.Collections.Generic;
using System.Linq;
using C7Engine.AI;
using Serilog;

namespace C7Engine {
	using System;
	using C7GameData;

	public class CityInteractions {
		private static ILogger log = Log.ForContext<CityInteractions>();

		public static City BuildCity(Tile tileWithNewCity, Player owner, string name) {
			GameData gameData = EngineStorage.gameData;
			City newCity = new City(tileWithNewCity, owner, name, gameData.ids.CreateID("city")) {
				foundedTurn = gameData.turn
			};
			if (owner.cities.Count == 0) {
				newCity.capital = true;
				newCity.AddBuilding(gameData.Buildings.Find(x => x.isCenterOfEmpire));
			}
			gameData.cities.Add(newCity);
			owner.cities.Add(newCity);
			tileWithNewCity.cityAtTile = newCity;
			Replay.Record(gameData, ReplayKind.CityFounded, owner, tileWithNewCity, name);
			CultureFlip.ProtectFromFlips(newCity, gameData, CultureFlip.SafeTurnsAfterTransfer);

			CityResident firstResident = new CityResident();
			firstResident.nationality = owner.civilization;
			firstResident.city = newCity;
			firstResident.citizenType = gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
			newCity.AddCitizen(firstResident);

			// Update owners before we assign the citizen so the tile owners are
			// accurate. We do this after adding the resident though, because
			// cities with zero residents are considered destroyed.
			gameData.UpdateTileOwners();

			// Now that the city exists and its borders have been established,
			// invalidate the trade network so it can be recomputed with this
			// new information.
			gameData.InvalidateCachedTradeNetwork();

			// Assigning citizens to tiles requires knowing luxuries, so this
			// has to happen after invalidating the trade network.
			CityTileAssignmentAI.AssignNewCitizenToTile(gameData, firstResident);

			newCity.SetItemBeingProduced(ChooseProducible.Choose(newCity, owner));

			// Redo corruption calculations after a city is created, since it
			// may change rank corruption values.
			owner.DoCorruptionCalculations(gameData);

			new MsgShowTemporaryPopup(owner.id, Translation.TrFormat("{0} founded: {1}", newCity.name, gameData.timeOptions.GetDisplayTime(TurnHandling.GetTurnNumber())), newCity.location).send();

			return newCity;
		}

		public static void CaptureCity(Player warmonger, City city) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			if (city.location.cityAtTile != city || previousOwner == warmonger) {
				return;
			}

			// Both must be computed before the owner changes.
			MsgCityCaptureOrDestroy victimNotice = previousOwner.isHuman
				? new MsgCityCaptureOrDestroy(warmonger.id, previousOwner.id, city, false)
				: null;
			int goldTransferred = city.goldOnDestruction;
			previousOwner.gold -= goldTransferred;
			warmonger.gold += goldTransferred;

			// TODO: capture non-combat units instead of disbanding them (see DestroyCity).
			city.location.DisbandNonDefendingUnits(previousOwner);
			// Losing the last king can eliminate the defending civilization
			// and destroy its cities synchronously while removing the garrison.
			if (city.location.cityAtTile != city) return;

			// Capturing doesn't cost citizens (it did in Civ2); a size 1 city
			// without culture is destroyed before it gets here, see
			// IsDestroyedOnCapture. Food and shields in storage are lost.
			city.foodStored = 0;
			city.SetStoredShields(0);

			// Before the transfer, so the city's culture still counts for its
			// previous owner.
			Resistance.OnCityCaptured(city, warmonger, gameData);
			WarWeariness.OnCityLost(city, warmonger);
			Attitude.RecordWarDamage(previousOwner, warmonger, 17);
			Attitude.OnCityCaptured(previousOwner, warmonger);
			VictoryPoints.OnCityCaptured(gameData, warmonger, city);

			bool wasCapital = city.IsCapital();
			TransferCity(city, warmonger, conquest: true);
			if (wasCapital) {
				SpaceRace.OnCapitalLost(gameData, previousOwner, warmonger);
			}
			Regicide.OnCityLost(gameData, previousOwner);

			victimNotice?.send();
		}

		// The part of its owner's gold that a defecting city takes along: an
		// equal share for each city, of which a town brings half and a city
		// three quarters. The last city brings all.
		internal static int GoldOfDefector(City city) {
			Player owner = city.owner;
			int gold = Math.Max(0, owner.gold);
			if (owner.cities.Count <= 1) return gold;
			int share = gold / owner.cities.Count;
			return city.residents.Count > owner.rules.MaximumLevel2CitySize ? share
				: city.residents.Count > owner.rules.MaximumLevel1CitySize ? share * 3 / 4 : share / 2;
		}

		// A city defects to the civilization whose culture swayed it, which has
		// agreed to take it in (see CultureFlip).
		internal static void DefectCity(City city, Player newOwner) => FlipCity(city, newOwner, tellNewOwner: false);

		// A city joins another civilization of its own will. Like in Civ3, the
		// units in it are lost, and so are its food, its shields, small wonders
		// and the ordinary buildings that make culture. Its share of the gold
		// goes with it, and it scores as a conquest. If the new owner has
		// neither citizens nor culture there, one citizen leaves.
		public static void FlipCity(City city, Player newOwner, bool tellNewOwner = true) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			if (city.location.cityAtTile != city || previousOwner == newOwner) {
				return;
			}

			foreach (MapUnit unit in city.location.unitsOnTile.Where(u => u.owner != newOwner).ToList()) {
				// Units loaded in an army or a ship go with it.
				if (gameData.mapUnits.Contains(unit)) {
					gameData.RemoveUnit(unit);
				}
			}

			if (city.location.cityAtTile != city) return;
			string cityName = city.name;
			Tile location = city.location;
			int gold = GoldOfDefector(city);
			previousOwner.gold -= gold;
			newOwner.gold += gold;
			VictoryPoints.OnCityCaptured(gameData, newOwner, city);
			Attitude.RecordWarDamage(previousOwner, newOwner, 16);
			if (city.residents.Count > 1 && city.GetCultureFor(newOwner) == 0
				&& city.residents.All(r => r.nationality != newOwner.civilization)) {
				city.RemoveCitizens(1);
				Attitude.RecordWarDamage(previousOwner, newOwner, 1);
			}
			city.foodStored = 0;
			city.SetStoredShields(0);
			if (!previousOwner.isHuman || !newOwner.isHuman) {
				city.turnsOfUnhappinessDueToPopRushing /= 2;
				city.turnsOfUnhappinessDueToDrafting /= 2;
			}
			TransferCity(city, newOwner, flip: true);
			Regicide.OnCityLost(gameData, previousOwner);

			if (previousOwner.isHuman) {
				new MsgCityFlipped(previousOwner.id, cityName, newOwner.civilization.name, location, gained: false).send();
			}
			if (newOwner.isHuman && tellNewOwner) {
				new MsgCityFlipped(newOwner.id, cityName, previousOwner.civilization.name, location, gained: true).send();
			}
		}

		// A city handed over in a deal. Its citizens, ordinary buildings and stores go
		// with it; the previous owner's units in it move to the nearest square
		// they may stand on (our choice: the manual doesn't say).
		public static void TradeCity(City city, Player newOwner) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			if (city.location.cityAtTile != city || previousOwner == newOwner || city.IsCapital()) {
				return;
			}
			List<MapUnit> units = city.location.unitsOnTile.Where(u => u.owner == previousOwner).ToList();
			TransferCity(city, newOwner);
			Trespass.MoveOut(gameData, newOwner, units);
			log.Information($"{previousOwner} handed {city.name} over to {newOwner}");
		}

		private static bool LostOnTransfer(Building building, bool conquest, bool flip, Rules rules) {
			if (building.isCenterOfEmpire || building.isSmallWonder) {
				return true;
			}
			if (building.IsGreatWonder()) {
				return false;
			}
			if (flip) {
				return building.culturePerTurn > 0;
			}
			return conquest && (building.culturePerTurn > 0 || GameData.rng.NextDouble() < rules.CaptureBuildingLossChance);
		}

		// Hands the city to its new owner: borders, production, the palace,
		// the previous owner's capital and corruption follow.
		private static void TransferCity(City city, Player newOwner, bool conquest = false, bool flip = false) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			if (city.IsCapital()) {
				previousOwner.justLostCapital = true;
			}

			var previousBorders = city.GetTilesWithinBorders();
			previousOwner.cities.Remove(city);
			newOwner.cities.Add(city);
			city.ClearOrders();
			city.owner = newOwner;
			Replay.Record(gameData, ReplayKind.CityTaken, newOwner, city.location, city.name);
			city.lastConquestTurn = conquest ? gameData.turn : null;
			CultureFlip.ProtectFromFlips(city, gameData, conquest ? CultureFlip.SafeTurnsAfterConquest : CultureFlip.SafeTurnsAfterTransfer);
			gameData.cityEconomyTrace?.Invoke(city, GameData.CityEvent.OwnerChanged);
			// The old ruler's celebration and riot streak don't carry over.
			// Evaluate unrest normally at the next turn boundary.
			city.celebratingWeLoveTheKingDay = false;
			city.isInCivilDisorder = false;
			city.turnsInCivilDisorder = 0;
			city.perPlayerCulture.TryAdd(newOwner, 0);
			// Editor help, "Retain Culture on Capture": the conqueror keeps the
			// full cultural value of the city. The buildings are lost as usual.
			if (conquest && gameData.rules.RetainCultureOnCapture)
				city.perPlayerCulture[newOwner] += city.perPlayerCulture.GetValueOrDefault(previousOwner);

			// Only physical buildings can be lost. Wonder grants follow the new owner.
			Building palace = gameData.Buildings.Find(x => x.isCenterOfEmpire);
			city.capital = false;
			city.constructed_buildings
				.Where(b => LostOnTransfer(b.building, conquest, flip, gameData.rules))
				.ToList()
				.ForEach(city.RemoveBuilding);

			// Clear and recompute border ownership, which also updates what each
			// player knows and the resources inside their borders.
			gameData.UpdateTileOwnersOnCityDestruction(city, previousBorders);

			// Resource access may have changed for both players. This has to
			// happen before choosing production, which looks at the network.
			gameData.InvalidateCachedTradeNetwork();

			gameData.CheckForCivDestructionAndNotifyUi(previousOwner, city.location);
			RelocateCapitalIfLost(previousOwner, palace);

			// Reassignment and production planning use the new empire's ranks,
			// trade connections and corruption centers, including a moved palace.
			previousOwner.DoCorruptionCalculations(gameData);
			newOwner.DoCorruptionCalculations(gameData);

			// Both the transferred town and neighboring cities can lose fields.
			// Move only displaced laborers, preserving manual specialists.
			foreach (Tile field in previousBorders) {
				if (field.personWorkingTile is CityResident worker)
					worker.city.RelocateBlockedWorker(worker, gameData);
			}

			Resistance.OnOwnerChanged(city, gameData);
			city.RecalculateCitizenMoods(gameData);
			city.SetItemBeingProduced(ChooseProducible.Choose(city, newOwner));
		}

		// Civ3 destroys a captured city of size 1 that has no culture at all,
		// unless its citizen is of the conqueror's own nationality, as when a
		// civilization takes back its own town. A city with culture can be
		// kept, and a human conqueror is asked whether to keep or raze it.
		//
		// The manual of the first release says that "cities of size 1 are not
		// destroyed when you occupy them"; patch 1.16f brought the culture rule,
		// which Play the World and Conquests keep. Firaxis did not document it:
		// this follows the players' reports on CivFanatics and Apolyton. Some say
		// the city needs 10 culture, enough to expand its borders, but most say
		// any culture saves it, which we follow.
		public static bool IsDestroyedOnCapture(City city, Player conqueror) {
			if (city.residents.Count != 1) {
				return false;
			}
			if (city.perPlayerCulture.Values.Sum() > 0) {
				return false;
			}
			return city.residents[0].nationality != conqueror.civilization;
		}

		// Destroys a city that an enemy took, with the attacker taking the owner's
		// gold. tellAttacker is for a city the attacker did not choose to raze.
		public static void RazeCity(Player attacker, City city, bool tellAttacker = false) {
			Player previousOwner = city.owner;

			// Both must be computed before DestroyCity removes the citizens.
			MsgCityRaised victimNotice = previousOwner.isHuman
				? new MsgCityRaised(attacker.id, previousOwner.id, city, false)
				: null;
			MsgCityRaised attackerNotice = tellAttacker && attacker.isHuman
				? new MsgCityRaised(attacker.id, previousOwner.id, city, true)
				: null;
			int goldTransferred = city.goldOnDestruction;
			previousOwner.gold -= goldTransferred;
			attacker.gold += goldTransferred;

			WarWeariness.OnCityLost(city, attacker);
			Attitude.RecordWarDamage(previousOwner, attacker, 16);
			// A town that falls apart when taken is a city lost, not a razing.
			if (tellAttacker) {
				Attitude.OnCityCaptured(previousOwner, attacker);
			} else {
				Attitude.OnCityRazed(previousOwner, attacker, EngineStorage.gameData.players);
			}

			bool wasCapital = city.IsCapital();
			DestroyCity(city);
			if (wasCapital) {
				SpaceRace.OnCapitalLost(EngineStorage.gameData, previousOwner, attacker);
			}
			Regicide.OnCityLost(EngineStorage.gameData, previousOwner);

			victimNotice?.send();
			attackerNotice?.send();
		}

		public static void DestroyCity(City city) {
			DestroyCity(city.location);
		}
		public static void DestroyCity(Tile tile) {
			DestroyCity(tile.XCoordinate, tile.YCoordinate);
		}

		public static void DestroyCity(int X, int Y) {
			GameData gameData = EngineStorage.gameData;
			Tile tile = gameData.map.tileAt(X, Y);
			City original = tile.cityAtTile;
			if (original == null) return;
			Player owner = original.owner;

			// TODO: this will get removed eventually, since we will be capturing non-combat units,
			// plus, it doesn't what it says, if the city is abandoned for example, ALL units are removed.
			// I am leaving it as it is for the moment.
			tile.DisbandNonDefendingUnits(owner);
			if (tile.cityAtTile != original) return;

			tile.cityAtTile.RemoveAllCitizens();
			tile.cityAtTile.owner.cities.Remove(tile.cityAtTile);

			gameData.cities.Remove(tile.cityAtTile);
			Replay.Record(gameData, ReplayKind.CityDestroyed, owner, tile, tile.cityAtTile.name);
			gameData.UpdateTileOwnersOnCityDestruction(tile.cityAtTile);

			new MsgCityDestroyed(tile.cityAtTile).send();

			gameData.CheckForCivDestructionAndNotifyUi(owner, tile);

			tile.cityAtTile = null;

			// Now that the city has been destroyed and tile owners updated,
			// invalidate the trade network in case removing this city cut off
			// resource access.
			gameData.InvalidateCachedTradeNetwork();

			// If that was the capital, the palace moves to another city.
			RelocateCapitalIfLost(owner, gameData.Buildings.Find(x => x.isCenterOfEmpire));

			// Redo corruption calculations after a city is destroyed, since it
			// may change rank corruption values.
			owner.DoCorruptionCalculations(gameData);
		}

		// How strongly a city claims to be the new capital when the old one is
		// lost, using Civ3's formula from
		// https://civfanatics.com/civ3/strategy/game-mechanics/free-palace-jump/:
		// 3 points per citizen of the owner's nationality, 1 per foreign citizen,
		// 1 per military unit in the city, and 1/2/3 points per neighboring
		// town/city/metropolis of the owner's within the rules'
		// CapitalNeighborDistance.
		public static int CapitalScore(Player owner, City city) {
			int score = 0;
			foreach (CityResident resident in city.residents) {
				score += resident.nationality == owner.civilization ? 3 : 1;
			}
			score += city.location.unitsOnTile.Count(u => u.owner == owner && u.IsCombatUnit());
			foreach (City neighbor in owner.cities) {
				if (neighbor != city && city.location.DistanceTo(neighbor.location) <= owner.rules.CapitalNeighborDistance) {
					score += neighbor.SizeLevel();
				}
			}
			return score;
		}

		// The city that becomes the capital when the old one is lost: the one
		// with the highest CapitalScore. Ties go to the city that comes first in
		// the owner's list of cities, which is founding order (as in Civ3, where
		// ties go to the first city in the database, usually the oldest). Null if
		// no cities are left.
		public static City ChooseNewCapital(Player owner) {
			City best = null;
			int bestScore = int.MinValue;
			foreach (City city in owner.cities) {
				int score = CapitalScore(owner, city);
				if (score > bestScore) {
					best = city;
					bestScore = score;
				}
			}
			return best;
		}

		// Moves the capital, and the palace, to the best remaining city when the
		// owner no longer has one (e.g. it was destroyed or abandoned). Any
		// Forbidden Palace in the new capital stays: its effects stack with the
		// capital's. Returns the new capital, or null if there was nothing to do.
		public static City RelocateCapitalIfLost(Player owner, Building palace) {
			if (owner.cities.Count == 0 || owner.cities.Any(c => c.IsCapital())) {
				return null;
			}
			City newCapital = ChooseNewCapital(owner);
			newCapital.capital = true;
			if (palace != null && !newCapital.constructed_buildings.Any(b => b.building == palace)) {
				newCapital.AddBuilding(palace);
			}
			log.Information($"{owner.civilization?.name} lost its capital; the palace moves to {newCapital.name}");
			return newCapital;
		}
	}
}
