using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using C7GameData;
using Serilog;

namespace C7Engine {

	public class TurnHandling {
		private static ILogger log = Log.ForContext<TurnHandling>();

		public static void OnBeginTurn() {
			GameData gameData = EngineStorage.gameData;
			log.Information("\n*** Beginning turn " + gameData.turn + " ***");
		}

		public static void OnEndTurn(Player player) {
			GameData gameData = EngineStorage.gameData;

			// A copy: an airfield, outpost or radar tower uses up its builders.
			var busyWorkers = gameData.mapUnits.Where(u => u.owner.id == player.id && u.WorkerJob != null).ToList();
			foreach (MapUnit busyWorker in busyWorkers)
				if (busyWorker.WorkerJob != null)
					_ = busyWorker.PerformEndOfTurnAction();

			MapUnit.SinkShipsAtSea(player, gameData);
			player.tileKnowledge.EndRecon();
		}

		public static void InitTurnData(Player player = null, bool skipTurn = false) {
			GameData gameData = EngineStorage.gameData;
			if (player == null) {
				foreach (MapUnit mapUnit in gameData.mapUnits)
					mapUnit.OnBeginTurn(skipTurn);
			} else {
				foreach (MapUnit mapUnit in gameData.mapUnits.Where(u => u.owner == player))
					mapUnit.OnBeginTurn(skipTurn);
			}
		}

		// Implements the game loop. This method is called when the game is started and when the player signals that they're done moving.
		public static async Task AdvanceTurn() {
			Stopwatch stopwatch = new Stopwatch();
			stopwatch.Start();
			GameData gameData = EngineStorage.gameData;

			// Loop ends with a function return once we reach the UI controller during the movement phase
			while (true) {
				bool firstTurn = GetTurnNumber() == 0;

				// Movement phase
				if (await PlayPlayerTurns(gameData, firstTurn)) {
					stopwatch.Stop();
					log.Debug("Turn time took " + stopwatch.ElapsedMilliseconds + " milliseconds");
					return;
				}

				// Clear all wait queue, so if a player ended the turn without handling all waited units, they are selected
				// at the same place in the order. Confirmed this is what Civ3 does.
				UnitInteractions.ClearWaitQueue();

				BarbarianInteractions.SpawnBarbarians(gameData);

				gameData.turn++;
				// Blockades and techs learned last turn change the trade routes.
				gameData.InvalidateCachedTradeNetwork();
				Trade.EndInterruptedSupplies(gameData);
				gameData.plague?.DoTurn(gameData);
				foreach (Player player in gameData.players) {
					if (player.GAHasEnded) {
						new MsgGoldenAgeEnded(player.id).send();
					}
					if (player.ScienceAgeHasEnded) {
						new MsgScienceAgeEnded(player.id).send();
					}

					player.MaybeSpawnBonusUnits(gameData);
					Attitude.DoTurn(player);
					foreach (City city in player.cities) {
						// A declaration of war can close a tile without a move.
						foreach (CityResident resident in city.residents)
							city.RelocateBlockedWorker(resident, gameData);
						// A blockade or a lost garrison can invalidate the AI's
						// assignments after it has already finished its moves.
						if (city.Governor != GovernorFocus.Manual ||
							(!player.isHuman && !player.isBarbarians && city.RecalculateCitizenMoods(gameData) == City.Mood.Unhappy))
							city.ReassignCitizens(gameData, manageMoods: true);
						if (AI.CityTileAssignmentAI.RescueHarvest(city, gameData))
							gameData.scenarioTrace?.Invoke(player, "harvest-rescue");
						else if (AI.CityTileAssignmentAI.PrepareForReturningResidents(city, gameData))
							gameData.scenarioTrace?.Invoke(player, "occupation-stockpile");
					}
					player.RecalculateCitizenMoods(gameData);
					player.DoCorruptionCalculations(gameData);

					AI.DomesticAI.CoverUnexpectedLoss(player, gameData);
				}

				foreach (Player player in gameData.players.ToList()) {
					await SettleTurn(player, gameData, GameData.rng);
				}

				var powers = new Demographics.PowerTable(gameData);
				foreach (Player player in gameData.players)
					player.UpdateHistory(gameData, powers);

				Tribute.UpdateCredits(gameData);
				Airfields.DoTurn(gameData);
				Colonies.DoTurn(gameData);
				Installations.DoTurn(gameData);
				Trade.ExpireDeals(gameData);
				Espionage.DoTurn(gameData);
				Reputation.DoTurn(gameData);
				Volcanoes.DoTurn(gameData, GameData.rng);
				TropicalDisease.StrikeUnits(gameData, GameData.rng);
				GlobalWarming.DoTurn(gameData, GameData.rng);
				ResourceDepletion.DoTurn(gameData, GameData.rng);
				await UnitedNations.DoTurn(gameData);
				ScenarioFlags.DoTurn(gameData);
				VictoryPoints.DoTurn(gameData);
				Replay.RecordBorders(gameData);

				CheckVictory(gameData);

				// Now that the turn is ending, do all the bookkeeping for the
				// start of the next turn. We don't put the "hasPlayedThisTurn"
				// logic in OnBeginTurn because OnBeginTurn is called when a
				// save game is loaded, and that would erase the saved information
				// about which players have played.
				OnBeginTurn();
				InitTurnData();
				WorldNews.DoTurn(gameData);
				foreach (Player player in gameData.players) {
					player.hasPlayedThisTurn = false;
				}
			}
		}

		/// <summary>
		/// Plays the turns for all the players in the game (including barbarians).
		/// </summary>
		/// <param name="gameData"></param>
		/// <param name="firstTurn"></param>
		/// <returns>true when it is time for the human to take control again</returns>
		private static async Task<bool> PlayPlayerTurns(GameData gameData, bool firstTurn) {
			// Order players: Human -> AI -> Barbarian AI
			var orderedPlayers = gameData.players.OrderByDescending(p => !p.isBarbarians).ThenByDescending(p => p.isHuman).ToList();
			foreach (Player player in orderedPlayers) {
				// A defeated UI controller still gets its turn, so control returns to the UI and the loop stops.
				if (player.hasPlayedThisTurn || (player.defeated && player.id != EngineStorage.uiControllerID)) {
					continue;
				}

				if (firstTurn && player.SitsOutFirstTurn()) {
					continue;
				}

				if (player.isBarbarians) {
					await BarbarianAI.PlayTurn(player, gameData);
				} else if (!player.isHuman && !player.defeated) {
					await PlayerAI.PlayTurn(player, gameData);
				}

				if (player.id != EngineStorage.uiControllerID) {
					OnEndTurn(player);
					player.hasPlayedThisTurn = true;
				}

				//Human player check. Let the human see what's going on even if they are in observer mode.
				if (player.id == EngineStorage.uiControllerID) {
					new MsgStartTurn().send();
					return true;
				}
			}
			return false;
		}

		///Eventually we'll have a game year or month or whatever, but for now this provides feedback on our progression
		public static int GetTurnNumber() {
			return EngineStorage.gameData.turn;
		}

		// What a civilization's turn brings, in the order of Conquests
		// (0x560460): budget, research, cities and war weariness. Civilizations
		// follow one another (0x4f612c), so each reckons with what the cities
		// of those before it did: a city that came over pays its new owner.
		internal static async Task SettleTurn(Player player, GameData gameData, Random random) {
			// The budget comes before the cities, so a unit they complete
			// costs nothing until next turn.
			player.DoPerTurnFinanceUpdates(gameData);
			player.DoPerTurnScienceUpdates(gameData, player.LastSettlement?.Beakers);
			WonderEffects.GreatLibrary(gameData, player);

			log.Information($"\n*** City turns for turn {gameData.turn}, player {player} ***");
			await CityTurn.PlayAll(player, gameData, random);
			// Cities riot over the weariness the player saw (0x560cb8).
			WarWeariness.DoTurn(player, gameData);
		}

		internal static void CheckVictory(GameData gameData) {
			if (gameData.gameOver)
				return; // Game is already over

			List<Tuple<Player, IVictory>> winners = [];

			foreach (Player player in gameData.players) {
				if (player.isBarbarians || player.defeated)
					continue;

				foreach (IVictory victory in gameData.victories) {
					VictoryStatus status = victory.Evaluate(player, gameData);
					if (victory.HasVictory(status)) {
						winners.Add(new Tuple<Player, IVictory>(player, victory));
						break;
					}
				}
			}

			if (winners.Count == 1) {
				DeclareVictory(winners[0].Item1, winners[0].Item2, gameData);
			} else if (winners.Count > 1) {
				// The best score wins, a coalition's summed; with victory
				// point scoring, the most victory points.
				var topScoring = winners.OrderByDescending(pv => VictoryPoints.On(gameData)
					? VictoryPoints.OfSide(gameData, pv.Item1) : Coalition.Score(gameData, pv.Item1)).First();
				DeclareVictory(topScoring.Item1, topScoring.Item2, gameData);
			}
		}

		// In a coalition game the winner's whole locked alliance wins with it
		// (see GameData.Winners).
		private static void DeclareVictory(Player winner, IVictory victory, GameData gameData) {
			Log.Information("Player {Winner} has wone a {Victory} victory!",
				winner, victory.Header());

			gameData.winner = winner;
			gameData.gameOver = true;

			new MsgVictory(winner, victory, gameData.Winners()).send();
		}
	}
}
