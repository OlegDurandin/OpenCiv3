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

		// Takes a city by force and keeps it.
		public static void CaptureCity(Player warmonger, City city) {
			if (city.location.cityAtTile != city || city.owner == warmonger) {
				return;
			}
			if (Assault(warmonger, city) is int gold) {
				KeepCity(warmonger, city, gold);
			}
		}

		// An AI takes a city and decides whether to keep it once the assault has
		// cost the city what it costs.
		internal static void AICapturesCity(Player ai, City city) {
			if (Assault(ai, city) is not int gold) {
				return;
			}
			if (CaptureAI.Razes(ai, city, EngineStorage.gameData)) {
				log.Information($"{ai} razes {city.name}");
				Raze(ai, city, gold, tellAttacker: false);
			} else {
				KeepCity(ai, city, gold);
			}
		}

		// What a city and its owner lose when an enemy enters, whether the city is
		// then kept or razed (Civ3Conquests.exe 0x5633c0). Returns the gold taken,
		// or null if the city didn't outlive its garrison.
		private static int? Assault(Player attacker, City city) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			int gold = city.goldOnDestruction;
			previousOwner.gold -= gold;
			attacker.gold += gold;

			// TODO: capture non-combat units instead of disbanding them (see DestroyCity).
			city.location.DisbandNonDefendingUnits(previousOwner);
			// Losing the last king can eliminate the defending civilization
			// and destroy its cities synchronously while removing the garrison.
			if (city.location.cityAtTile != city) return null;

			VictoryPoints.OnCityCaptured(gameData, attacker, city);
			Attitude.RecordWarDamage(previousOwner, attacker, 16);
			LoseCitizenToStrangers(city, attacker);
			return gold;
		}

		// A city whose new owner has neither citizens nor culture there loses a
		// citizen, any of them. The last one stays (but see IsDestroyedOnCapture).
		private static void LoseCitizenToStrangers(City city, Player newOwner) {
			if (city.residents.Count > 1 && !HasTiesTo(city, newOwner)) {
				city.RemoveRandomCitizen();
				Attitude.RecordWarDamage(city.owner, newOwner, 1);
			}
		}

		private static bool HasCompatriots(City city, Player player) =>
			city.residents.Any(r => r.nationality == player.civilization);

		private static bool HasTiesTo(City city, Player player) =>
			city.GetCultureFor(player) != 0 || HasCompatriots(city, player);

		// Food and shields in storage are lost whenever a city changes hands. A
		// city that did not go by treaty also forgets half its anger at hurried
		// production and the draft, unless both owners are human.
		private static void EmptyStores(City city) {
			city.foodStored = 0;
			city.SetStoredShields(0);
		}

		private static void HalveAnger(City city, Player previousOwner, Player newOwner) {
			if (!previousOwner.isHuman || !newOwner.isHuman) {
				city.turnsOfUnhappinessDueToPopRushing /= 2;
				city.turnsOfUnhappinessDueToDrafting /= 2;
			}
		}

		private static void KeepCity(Player warmonger, City city, int gold) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			MsgCityCaptureOrDestroy victimNotice = previousOwner.isHuman
				? new MsgCityCaptureOrDestroy(warmonger.id, previousOwner.id, city, false) { goldTaken = gold }
				: null;

			EmptyStores(city);
			HalveAnger(city, previousOwner, warmonger);

			// Before the transfer, so the city's culture still counts for its
			// previous owner.
			Resistance.OnCityCaptured(city, warmonger, gameData);
			WarWeariness.OnCityLost(city, warmonger);
			Attitude.OnCityCaptured(previousOwner, warmonger);

			bool wasCapital = city.IsCapital();
			TransferCity(city, warmonger, conquest: true);
			if (wasCapital) {
				SpaceRace.OnCapitalLost(gameData, previousOwner, warmonger);
			}
			Regicide.OnCityLost(gameData, previousOwner);

			victimNotice?.send();
		}

		// A city defects to the civilization whose culture swayed it, which has
		// agreed to take it in (see CultureFlip).
		internal static void DefectCity(City city, Player newOwner) => FlipCity(city, newOwner, tellNewOwner: false);

		// A city joins another civilization of its own will. Like in Civ3, the
		// units in it are lost, and so are its food, its shields, small wonders
		// and the ordinary buildings that make culture. Its share of the gold
		// goes with it, and it scores as a conquest. If the new owner has
		// neither citizens nor culture there, one citizen leaves; a town of one
		// that would not survive a conquest doesn't survive this either.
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
			int gold = city.goldOnDestruction;
			previousOwner.gold -= gold;
			newOwner.gold += gold;
			VictoryPoints.OnCityCaptured(gameData, newOwner, city);
			Attitude.RecordWarDamage(previousOwner, newOwner, 16);
			if (IsDestroyedOnCapture(city, newOwner)) {
				var notices = new[] { previousOwner, newOwner }.Where(p => p.isHuman)
					.Select(p => new MsgCityRaised(newOwner.id, previousOwner.id, city, p == newOwner) { goldTaken = gold }).ToList();
				DestroyCity(city);
				Regicide.OnCityLost(gameData, previousOwner);
				notices.ForEach(n => n.send());
				return;
			}
			LoseCitizenToStrangers(city, newOwner);
			EmptyStores(city);
			HalveAnger(city, previousOwner, newOwner);
			TransferCity(city, newOwner);
			Regicide.OnCityLost(gameData, previousOwner);

			if (previousOwner.isHuman) {
				new MsgCityFlipped(previousOwner.id, cityName, newOwner.civilization.name, location, gained: false).send();
			}
			if (newOwner.isHuman && tellNewOwner) {
				new MsgCityFlipped(newOwner.id, cityName, previousOwner.civilization.name, location, gained: true).send();
			}
		}

		// A city handed over in a deal. Its citizens go with it, and so do its
		// buildings but for those that any change of owner costs. Its stores are
		// lost, and the previous owner's units in it move to the nearest square
		// they may stand on.
		public static void TradeCity(City city, Player newOwner) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			if (city.location.cityAtTile != city || previousOwner == newOwner || city.IsCapital()) {
				return;
			}
			List<MapUnit> units = city.location.unitsOnTile.Where(u => u.owner == previousOwner).ToList();
			EmptyStores(city);
			TransferCity(city, newOwner);
			Trespass.MoveOut(gameData, newOwner, units);
			log.Information($"{previousOwner} handed {city.name} over to {newOwner}");
		}

		// The palace, small wonders and the ordinary buildings that make culture
		// never pass to a new owner. A conquest may ruin any other ordinary
		// building too, unless compatriots of the conqueror live in the city.
		private static bool LostOnTransfer(Building building, bool atRisk, Rules rules) {
			if (building.isCenterOfEmpire || building.isSmallWonder) {
				return true;
			}
			if (building.IsGreatWonder()) {
				return false;
			}
			return building.culturePerTurn > 0 || (atRisk && GameData.rng.NextDouble() < rules.CaptureBuildingLossChance);
		}

		// Hands the city to its new owner: borders, production, the palace,
		// the previous owner's capital and corruption follow.
		private static void TransferCity(City city, Player newOwner, bool conquest = false) {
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
			bool atRisk = conquest && !HasCompatriots(city, newOwner);
			city.constructed_buildings
				.Where(b => LostOnTransfer(b.building, atRisk, gameData.rules))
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

		// Conquests destroys a city of size 1 when it is taken (0x564074), unless
		// its culture has already expanded its borders, its citizen is not of its
		// owner's nationality, or the conqueror has culture there.
		public static bool IsDestroyedOnCapture(City city, Player conqueror) {
			return city.residents.Count == 1
				&& city.residents[0].nationality == city.owner.civilization
				&& city.GetBorderExpansionLevel() == 1
				&& !HasTiesTo(city, conqueror);
		}

		// Destroys a city that an enemy took, with the attacker taking the owner's
		// gold. tellAttacker is for a city the attacker did not choose to raze.
		public static void RazeCity(Player attacker, City city, bool tellAttacker = false) {
			if (Assault(attacker, city) is int gold) {
				Raze(attacker, city, gold, tellAttacker);
			}
		}

		private static void Raze(Player attacker, City city, int gold, bool tellAttacker) {
			GameData gameData = EngineStorage.gameData;
			Player previousOwner = city.owner;
			Tile location = city.location;

			MsgCityRaised victimNotice = previousOwner.isHuman
				? new MsgCityRaised(attacker.id, previousOwner.id, city, false) { goldTaken = gold }
				: null;
			MsgCityRaised attackerNotice = tellAttacker && attacker.isHuman
				? new MsgCityRaised(attacker.id, previousOwner.id, city, true) { goldTaken = gold }
				: null;

			WarWeariness.OnCityLost(city, attacker);
			// A town that falls apart when taken is a city lost, not a razing.
			if (tellAttacker) {
				Attitude.OnCityCaptured(previousOwner, attacker);
			} else {
				Attitude.OnCityRazed(previousOwner, attacker, gameData.players);
			}

			bool wasCapital = city.IsCapital();
			int captives = city.residents.Count / 2;
			DestroyCity(city);
			TakeCaptives(gameData, attacker, previousOwner.civilization, location, captives);
			if (wasCapital) {
				SpaceRace.OnCapitalLost(gameData, previousOwner, attacker);
			}
			Regicide.OnCityLost(gameData, previousOwner);

			victimNotice?.send();
			attackerNotice?.send();
		}

		// Half the citizens of a razed city, rounded down, become workers of the
		// razer's with the nationality of the city's owner (0x563320).
		private static void TakeCaptives(GameData gameData, Player attacker, Civilization nationality, Tile location, int count) {
			UnitPrototype type = gameData.unitPrototypes.Find(p => p.name == gameData.rules.SlaveUnit);
			if (type == null || !type.IsLandUnit()) return;
			for (int i = 0; i < count; i++) {
				gameData.SpawnUnit(attacker, type, location).nationality = nationality;
			}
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

			// The ruins come after the borders and sight were updated. Whoever
			// sees the square notices them, and so does the city's own people.
			foreach (Player witness in gameData.players) {
				if (witness == owner || witness.tileKnowledge.isActiveTile(tile)) {
					witness.tileKnowledge.TileSeen(tile);
				}
			}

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
