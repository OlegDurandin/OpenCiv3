using System.Linq;
using System.Threading.Tasks;
using Serilog;

namespace C7Engine {
	using System;
	using C7GameData;

	public abstract class MessageToEngine {
		public abstract void process();

		public void send() {
			EngineStorage.pendingMessages.Enqueue(this);
		}
	}

	public class MsgShutdownEngine : MessageToEngine {
		private ILogger log = Log.ForContext<MsgShutdownEngine>();

		public override void process() {
			log.Information("Engine received shutdown message.");
		}
	}

	public class MsgSetFortification : MessageToEngine {
		private ID unitID;
		private bool fortifyElseWake;

		public MsgSetFortification(ID unitID, bool fortifyElseWake) {
			this.unitID = unitID;
			this.fortifyElseWake = fortifyElseWake;
		}

		public override void process() {
			MapUnit unit = EngineStorage.gameData.GetUnit(unitID);

			// Simply do nothing if we weren't given a valid GUID. TODO: Maybe this is an error we need to handle? In an MP game, we should reject
			// invalid actions at the server level but at the client level an invalid action received from the server indicates a desync.
			if (unit != null) {
				if (fortifyElseWake)
					unit.Fortify();
				else
					unit.Wake();
			}
		}
	}

	public class MsgMoveUnit : MessageToEngine {
		private ID unitID;
		private TileDirection dir;

		public MsgMoveUnit(ID unitID, TileDirection dir) {
			this.unitID = unitID;
			this.dir = dir;
		}

		public override async void process() {
			MapUnit unit = EngineStorage.gameData.GetUnit(unitID);
			if (unit == null) return;

			await unit.Move(dir, true);
		}
	}

	public class MsgSetUnitPath : MessageToEngine {
		private ID unitID;
		private TilePath path;

		public MsgSetUnitPath(ID unitID, TilePath path) {
			this.unitID = unitID;
			this.path = path;
		}

		public override async void process() {
			MapUnit unit = EngineStorage.gameData.GetUnit(unitID);
			if (unit == null) return;

			await unit.SetUnitPath(path);
		}
	}

	public class MsgMoveGroup(Player player, Pathing.GroupMove group, TilePath route) : MessageToEngine {
		public override async void process() {
			await group.Execute(player, route);
		}
	}

	// Confirmations can outlive the selection, the unit's orders or even
	// a loaded game. Only the original unit at the original site may act.
	internal sealed class UnitOrderSource(MapUnit unit) {
		private readonly Player owner = unit?.owner;
		private readonly Tile location = unit?.location;
		private readonly UnitPrototype type = unit?.unitType;
		private readonly int turn = EngineStorage.gameData.turn;

		public MapUnit Resolve() {
			var game = EngineStorage.gameData;
			return unit != null && game.turn == turn && unit.owner == owner && unit.location == location
				&& unit.unitType == type && game.GetUnit(unit.id) == unit ? unit : null;
		}
	}

	public class MsgBombard : MessageToEngine {
		private readonly UnitOrderSource source;
		private readonly ID victimID;
		private readonly MapUnit.BombardTarget kind;
		private readonly int tileX, tileY;

		public MsgBombard(MapUnit unit, Tile tile, MapUnit.BombardTarget kind) {
			source = new(unit);
			victimID = unit.BombardVictim(tile, kind)?.id;
			this.kind = kind;
			tileX = tile.XCoordinate;
			tileY = tile.YCoordinate;
		}

		public override async void process() {
			MapUnit unit = source.Resolve();
			Tile tile = EngineStorage.gameData.map.tileAt(tileX, tileY);
			if (unit == null || !unit.movementPoints.canMove
					|| !unit.CanBombardTile(tile, out var current) || current != kind
					|| unit.BombardVictim(tile, current)?.id != victimID) return;
			await unit.Bombard(tile);
		}
	}

	// A plane's mission on a square: bombing, precision bombing, recon or
	// rebasing there.
	public class MsgAirMission : MessageToEngine {
		private readonly UnitOrderSource source;
		private readonly City targetCity;
		private readonly Player targetOwner;
		private readonly int tileX;
		private readonly int tileY;
		private readonly UnitAction mission;

		public MsgAirMission(MapUnit unit, Tile tile, UnitAction mission) {
			source = new(unit);
			targetCity = tile.cityAtTile;
			targetOwner = targetCity?.owner;
			this.tileX = tile.XCoordinate;
			this.tileY = tile.YCoordinate;
			this.mission = mission;
		}

		public override async void process() {
			MapUnit unit = source.Resolve();
			Tile tile = EngineStorage.gameData.map.tileAt(tileX, tileY);
			if (unit == null || !Tile.IsTileValid(tile)) return;
			if (mission == UnitAction.PrecisionBombing
					&& (tile.cityAtTile != targetCity || targetCity?.owner != targetOwner)) return;

			switch (mission) {
				case UnitAction.Bombing:
					if (unit.CanBombTile(tile)) await unit.Bombard(tile);
					break;
				case UnitAction.PrecisionBombing:
					if (unit.CanPrecisionBombTile(tile)) await unit.Bombard(tile, precision: true);
					break;
				case UnitAction.Recon:
					unit.Recon(tile);
					break;
				case UnitAction.Rebase:
					unit.Rebase(tile);
					break;
				case UnitAction.Airlift:
					unit.Airlift(tile);
					break;
				case UnitAction.Airdrop:
					unit.Airdrop(tile);
					break;
			}
		}
	}

	public class MsgLoadToTransport : MessageToEngine {
		private readonly UnitOrderSource source;
		private readonly ID transportUnitId;

		public MsgLoadToTransport(ID unitID, ID transportUnitId = null) {
			source = new(EngineStorage.gameData.GetUnit(unitID));
			this.transportUnitId = transportUnitId;
		}

		public override void process() {
			var unit = source.Resolve();
			if (unit == null || unit.IsLoaded() || !Tile.IsTileValid(unit.location)) return;
			// A choice made in the UI can be stale. Apply the same restrictions
			// as the picker, and never substitute a different ship.
			var candidates = unit.GetTransportsToBoard(unit.location);
			var transport = transportUnitId == null ? candidates.FirstOrDefault()
				: candidates.Find(t => t.id == transportUnitId);
			if (transport != null && transport.location == unit.location)
				unit.BoardTransport(transport);
		}
	}

	public class MsgUnloadTransport : MessageToEngine {
		private readonly UnitOrderSource source;

		public MsgUnloadTransport(ID transportUnitId) {
			source = new(EngineStorage.gameData.GetUnit(transportUnitId));
		}

		public override void process() {
			MapUnit transportUnit = source.Resolve();
			if (transportUnit == null || !transportUnit.CanUnloadHere()) return;
			foreach (MapUnit unit in transportUnit.location.unitsOnTile) {
				if (unit.loadedOnUnitId == transportUnit.id) {
					unit.UnboardTransport(transportUnit);
				}
			}
			new MsgTransportUnloaded(transportUnit).send();
		}
	}

	// A generic class that allows the UI to have the game engine run some
	// action, assumed to be on a unit.
	//
	// Actions that require more than a 1 or 2 line lambda should probably use
	// a custom subclass.
	public class ActionToEngineMsg : MessageToEngine {
		private Func<Task> action;
		public ActionToEngineMsg(Func<Task> action) {
			this.action = action;
		}
		public ActionToEngineMsg(Action action) {
			this.action = () => {
				action();
				return Task.CompletedTask;
			};
		}

		public override void process() {
			action();
		}
	}

	// Switches the player government to anarchy and determines when the player
	// can exit anarchy.
	public class StartGovernmentTransitionMsg : MessageToEngine {
		private Player player;

		public StartGovernmentTransitionMsg(Player p) {
			player = p;
		}

		public override void process() {
			GameData gD = EngineStorage.gameData;
			if (player.BeginRevolution(gD))
				new MsgUpdateUiAfterDomesticChange().send();
		}
	}

	public class SelectGovernmentMsg : MessageToEngine {
		private Player player;
		private Government government;

		public SelectGovernmentMsg(Player player, Government government) {
			this.player = player;
			this.government = government;
		}

		public override void process() {
			player.AdoptGovernment(EngineStorage.gameData, government);
		}
	}

	// A Class that allows the UI to have the game engine run some
	// terraform action.
	public class MsgStartWorkerJob(MapUnit worker, Terraform action, TerrainImprovement replacement = null) : MessageToEngine {
		private readonly UnitOrderSource source = new(worker);

		public override void process() {
			var unit = source.Resolve();
			if (unit == null || !unit.movementPoints.canMove || unit.IsLoaded() || unit.WorkerJob != null
					|| action == null || unit.location.overlays.GetReplacementTarget(action) != replacement) return;
			unit.PerformTerraformAction(action);
		}
	}

	public class MsgChooseProduction : MessageToEngine {
		private ID cityID;
		private string producibleName;

		public MsgChooseProduction(ID cityID, string producibleName) {
			this.cityID = cityID;
			this.producibleName = producibleName;
		}

		public override void process() {
			City city = EngineStorage.gameData.cities.Find(c => c.id == cityID);
			if (city != null) {
				foreach (IProducible producible in city.ListProductionOptions(EngineStorage.gameData)) {
					if (producible.name == producibleName) {
						city.SetItemBeingProduced(producible);
						break;
					}
				}
			}
		}
	}

	public class MsgChooseResearch : MessageToEngine {
		private Tech tech;
		private AdvisorState advisorState;
		private SelectionMode selectionMode;

		public enum AdvisorState : byte {
			DontShow,
			Show,
		}
		public enum SelectionMode : byte {
			Single,
			Multi,
		}

		public MsgChooseResearch(Tech tech, AdvisorState advisorState, SelectionMode selectionMode = SelectionMode.Single) {
			this.tech = tech;
			this.advisorState = advisorState;
			this.selectionMode = selectionMode;
		}

		public override void process() {
			Player player = EngineStorage.gameData.GetFirstHumanPlayer();

			bool isTechEraBeyondPlayerEra = EraUtils.GetEraIndex(tech.EraCivilopediaName) > EraUtils.GetEraIndex(player.eraCivilopediaName);
			if (player.knownTechs.Contains(tech.id) || isTechEraBeyondPlayerEra && !tech.IsFutureTech)
				return;
			if (player.currentlyResearchedTech == tech.id && player.ResearchQueue.Count == 1) {
				return;
			}

			// Start the tech queueing process
			// and start researching the first tech in the queue
			// or append a new queue to the current one if it's a multiselection process
			if (selectionMode == SelectionMode.Single) {
				player.CalculateFreshTechQueueAndAssignNewCurrent(tech);
			} else {
				player.CalculateTechQueueAndAppendToCurrentQueue(tech);

			}

			// update the UI
			if (advisorState == AdvisorState.Show) {

				new MsgShowScienceAdvisor().send();
			}
		}
	}

	public class MsgReviseResearchQueue : MessageToEngine {
		private readonly Tech[] original;
		private readonly Tech[] plan;

		public MsgReviseResearchQueue(Tech[] original, Tech[] plan) {
			this.original = original.ToArray();
			this.plan = plan.ToArray();
		}

		public override void process() {
			Player player = EngineStorage.gameData.GetFirstHumanPlayer();
			player.TryReviseResearchQueue(original, plan);
			// Redraw the actual queue even if a trade invalidated the draft.
			new MsgShowScienceAdvisor().send();
		}
	}

	/// <summary>
	/// Spends a free tech advance on the given tech, then asks what to research next.
	/// </summary>
	public class MsgClaimFreeTech : MessageToEngine {
		private Tech tech;

		public MsgClaimFreeTech(Tech tech) {
			this.tech = tech;
		}

		public override void process() {
			Player player = EngineStorage.gameData.GetFirstHumanPlayer();
			if (!player.ClaimFreeTech(EngineStorage.gameData, tech)) {
				return;
			}
			new MsgPromptResearch().send();
		}
	}

	public class MsgChangeSliders : MessageToEngine {
		public enum DomesticPolicyChoice {
			MoreScience,
			LessScience,
			MoreLuxury,
			LessLuxury,
		}

		private ID controllerId;
		private DomesticPolicyChoice policyChoice;

		public MsgChangeSliders(ID controllerId, DomesticPolicyChoice policyChoice) {
			this.controllerId = controllerId;
			this.policyChoice = policyChoice;
		}

		public override void process() {
			Player player = null;
			EngineStorage.ReadGameData(data => {
				player = data.players.First(p => p.id == controllerId);
			});

			switch (policyChoice) {
				case DomesticPolicyChoice.MoreScience:
					MoreScience(player);
					break;
				case DomesticPolicyChoice.LessScience:
					LessScience(player);
					break;
				case DomesticPolicyChoice.MoreLuxury:
					MoreLuxury(player);
					break;
				case DomesticPolicyChoice.LessLuxury:
					LessLuxury(player);
					break;
				default:
					throw new ArgumentOutOfRangeException();
			}

			// Update the ui to reflect our changes.
			new MsgUpdateUiAfterDomesticChange().send();
		}

		// Increase our science rate, taking away from tax rate if we can,
		// otherwise decrease the luxury rate.
		private void MoreScience(Player player) {
			if (player.scienceRate >= player.maxScienceRate) {
				return;
			}

			player.scienceRate++;
			if (player.taxRate > 0) {
				player.taxRate--;
			} else {
				player.luxuryRate--;
			}
		}

		// Ditto for luxury.
		private static void MoreLuxury(Player player) {
			if (player.luxuryRate == player.maxLuxuryRate) {
				return;
			}

			player.luxuryRate++;
			if (player.taxRate > 0) {
				player.taxRate--;
			} else {
				player.scienceRate--;
			}
		}

		// Decreasing is easier, we decrease the requested slider and bump
		// up the tax rate.
		private static void LessScience(Player player) {
			if (player.scienceRate == player.minScienceRate) {
				return;
			}

			player.scienceRate--;
			player.taxRate++;
		}

		private static void LessLuxury(Player player) {
			if (player.luxuryRate == player.minLuxuryRate) {
				return;
			}

			player.luxuryRate--;
			player.taxRate++;
		}
	}

	public class MsgEndTurn : MessageToEngine {
		public string ResumeFolder { get; init; }

		public override async void process() => await EndTurn();

		internal Task EndTurn() {
			Player controller = EngineStorage.gameData.GetPlayer(EngineStorage.uiControllerID);

			// This message runs after preceding orders and their animations.
			// Save before worker actions, ship losses or AI decisions mutate the turn.
			if (ResumeFolder != null && controller.isHuman && !EngineStorage.HasPendingAnimations())
				Autosave.Suspend(EngineStorage.gameData, ResumeFolder);

			TurnHandling.OnEndTurn(controller);

			// Reorder the unit list so that non-busy units will be selected
			// first.
			controller.units.Sort((x, y) => x.IsBusy().CompareTo(y.IsBusy()));

			controller.hasPlayedThisTurn = true;
			return TurnHandling.AdvanceTurn();
		}
	}

	public class MsgPerformUnitAction : MessageToEngine {
		private MapUnit unit;
		public MsgPerformUnitAction(MapUnit unit) {
			this.unit = unit;
		}

		public override async void process() {
			await unit.PerformBusyAction();
		}
	}

	public class MsgDoHurryProduction(City city, Player payer, City.HurryProductionDetails confirmed) : MessageToEngine {
		public override void process() {
			if (confirmed == null || city.owner != payer || !payer.cities.Contains(city)
					|| city.location.cityAtTile != city || !city.TryHurryProduction(confirmed)) return;
			city.RecalculateCitizenMoods(EngineStorage.gameData);
			new MsgProductionHurried(city).send();
		}
	}

	public class MsgDoCaptureCity(Player attacker, City city) : MessageToEngine {
		public override void process() {
			CityInteractions.CaptureCity(attacker, city);
		}
	}

	public class MsgDoRazeCity(Player attacker, City city) : MessageToEngine {
		public override void process() {
			CityInteractions.RazeCity(attacker, city);
		}
	}

	public class MsgDoStopWorkerAction : MessageToEngine {
		private MapUnit worker;
		public MsgDoStopWorkerAction(MapUnit worker) {
			this.worker = worker;
		}

		public override void process() {
			this.worker.resetWorkerJob();
			this.worker.StopAutomation();
			if (!this.worker.movementPoints.canMove)
				new MsgShowTemporaryPopup(this.worker.owner.id, Translation.Tr("This unit has already moved."), this.worker.location).send();
		}
	}

	public class MsgSetAnimationsEnabled : MessageToEngine {
		private bool enabled;

		public MsgSetAnimationsEnabled(bool enabled) {
			this.enabled = enabled;
		}

		public override void process() {
			EngineStorage.animationsEnabled = enabled;
		}
	}

	public class MsgToggleAnimationsEnabled : MessageToEngine {

		public MsgToggleAnimationsEnabled() {
		}

		public override void process() {
			EngineStorage.animationsEnabled = !EngineStorage.animationsEnabled;
		}
	}

	internal class MsgBuildCity(UnitOrderSource source, string name) : MessageToEngine {

		public override async void process() {
			var unit = source.Resolve();
			if (unit == null || unit.IsLoaded() || !unit.movementPoints.canMove) return;
			City? city = await unit.BuildCity(name);
			if (city != null) {
				new MsgCityCreated(city).send();
			}
		}
	}

	// Renames one of the player's cities. A blank name changes nothing.
	public class MsgRenameCity(ID cityId, ID playerId, string name) : MessageToEngine {
		public const int MaxLength = 32;

		internal static string Clean(string name) {
			string trimmed = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
			return trimmed.Length <= MaxLength ? trimmed : trimmed[..MaxLength].Trim();
		}

		public override void process() {
			City city = EngineStorage.gameData.cities.Find(c => c.id == cityId);
			string clean = Clean(name);
			if (city != null && city.owner.id == playerId && clean != "") {
				city.name = clean;
			}
		}
	}

	// Renames one of the player's units. A blank name gives it back the name
	// of its type.
	public class MsgRenameUnit(ID unitId, ID playerId, string name) : MessageToEngine {
		public override void process() {
			MapUnit unit = EngineStorage.gameData.GetUnit(unitId);
			if (unit == null || unit.owner.id != playerId) return;
			string clean = MsgRenameCity.Clean(name);
			// A translated type name typed back in is no name of its own.
			unit.name = clean == "" || clean == Translation.Tr(unit.unitType.name) ? unit.unitType.name : clean;
		}
	}

	public class MsgDiplomacyCompleted : MessageToEngine {
		public override void process() { }
	}
	public class MsgTributeAnswer(bool pay) : MessageToEngine {
		public readonly bool pay = pay;
		public override void process() { }
	}
	// Whether the human takes in a city that wants to join (see CultureFlip).
	public class MsgCityWantsToJoinAnswer(bool accept) : MessageToEngine {
		public readonly bool accept = accept;
		public override void process() { }
	}
	// Whether the human owner of the United Nations calls an election.
	public class MsgUNCallElectionAnswer(bool call) : MessageToEngine {
		public readonly bool call = call;
		public override void process() { }
	}
	// The candidate a human votes for in a United Nations election, or null
	// to abstain.
	public class MsgUNVoteAnswer(ID candidate) : MessageToEngine {
		public readonly ID candidate = candidate;
		public override void process() { }
	}
	public class MsgLeaveTerritoryAnswer(bool withdraw) : MessageToEngine {
		public readonly bool withdraw = withdraw;
		public override void process() { }
	}
	public class MsgUiDisengaged : MessageToEngine {
		public override void process() { }
	}
}
