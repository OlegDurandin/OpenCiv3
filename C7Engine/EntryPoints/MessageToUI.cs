namespace C7Engine {
	using C7GameData;
	using System;
	using System.Collections.Generic;
	using System.Linq;

	public interface IMessageToUI {
		public void send();
	}

	public class MessageToUI : IMessageToUI {
		public void send() {
			EngineStorage.messagesToUI.Enqueue(this);
		}
	}

	public class AnimationMessage : IMessageToUI {
		internal Guid animationId = Guid.NewGuid();

		public void send() {
			EngineStorage.animationMessages.Enqueue(this);
		}

		public void markCompleted() {
			if (EngineStorage.pendingAnimations.TryGetValue(animationId, out var tcs)) {
				EngineStorage.pendingAnimations.Remove(animationId);
				tcs.TrySetResult(true);
			}
		}
	}

	public class MsgStartUnitAnimation : AnimationMessage {
		public ID unitID;
		public MapUnit.AnimatedAction action;
		public AnimationEnding ending;

		public MsgStartUnitAnimation(MapUnit unit, MapUnit.AnimatedAction action, AnimationEnding ending) {
			this.unitID = unit.id;
			this.action = action;
			this.ending = ending;
		}
	}

	public class MsgStartEffectAnimation : AnimationMessage {
		public int tileIndex;
		public AnimatedEffect effect;
		public AnimationEnding ending;

		public MsgStartEffectAnimation(Tile tile, AnimatedEffect effect, AnimationEnding ending) {
			this.tileIndex = EngineStorage.gameData.map.tileCoordsToIndex(tile.XCoordinate, tile.YCoordinate);
			this.effect = effect;
			this.ending = ending;
		}
	}

	public class MsgNewGame : MessageToUI {
		public ID controllerId;

		public MsgNewGame(ID controllerId) {
			this.controllerId = controllerId;
		}
	}
	public class MsgStartTurn : MessageToUI { }
	public class MsgGameMainMenu : MessageToUI { }

	public class MsgDiplomacyPopUp : MessageToUI { }

	public class MsgRefuseContact : MessageToUI {
		public ID opponentId;

		public MsgRefuseContact(ID opponentId) {
			this.opponentId = opponentId;
		}
	}

	public class MsgAlreadyInRevolution : MessageToUI {
		public ID controllerId;

		public MsgAlreadyInRevolution(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	public class MsgConfirmStartRevolution : MessageToUI {
		public ID controllerId;

		public MsgConfirmStartRevolution(ID controllerId) {
			this.controllerId = controllerId;
		}
	}
	public class MsgDescendIntoAnarchy : MessageToUI {
		public ID controllerId;
		public Government government;

		public MsgDescendIntoAnarchy(ID controllerId, Government government) {
			this.controllerId = controllerId;
			this.government = government;
		}
	}

	public class MsgScienceGuidance : MessageToUI { }
	public class MsgShowScienceAdvisor : MessageToUI { }

	// Asks the player to pick a tech, or to spend a free tech advance.
	public class MsgPromptResearch : MessageToUI { }

	public class MsgUpdateUiAfterDomesticChange : MessageToUI { }

	public class MsgWarDeclarationNotification : MessageToUI {
		public Player aggressor;
		public Player opponent;

		public MsgWarDeclarationNotification(Player aggressor, Player opponent) {
			this.aggressor = aggressor;
			this.opponent = opponent;
		}
	}

	public class MsgNameCity(MapUnit settler, string name) : MessageToUI {
		private readonly UnitOrderSource source = new(settler);
		public readonly string nextCityName = name;
		public void Confirm(string cityName) => new MsgBuildCity(source, cityName).send();
	}

	// Foreign
	public class MsgWarDeclarationConfirmation : MessageToUI {
		public ID aggressorId;
		public ID opponentId;
		public Action callback;

		public MsgWarDeclarationConfirmation(ID aggressorId, ID opponentId, Action callback) {
			this.aggressorId = aggressorId;
			this.opponentId = opponentId;
			this.callback = callback;
		}
	}

	// Asks before the player cancels an agreement with another civ.
	public class MsgConfirmCancelAgreement(string message, Action onConfirm) : MessageToUI {
		public string message = message;
		public Action onConfirm = onConfirm;
	}

	// Military
	public class MsgDiplomacyWarDeclarationConfirmation(ID aggressorId, ID opponentId, Action callback)
		: MsgWarDeclarationConfirmation(aggressorId, opponentId, callback);

	public class MsgCityDestroyed : MessageToUI {
		public City city;

		public MsgCityDestroyed(City city) {
			this.city = city;
		}
	}

	public class MsgCityRaised : MessageToUI {
		public ID controllerId;
		public ID ownerId;
		public City city;
		public int goldTaken;
		public bool controllerWon;

		public MsgCityRaised(ID controllerId, ID ownerId, City city, bool controllerWon) {
			this.controllerId = controllerId;
			this.ownerId = ownerId;
			this.city = city;
			this.goldTaken = city.goldOnDestruction;
			this.controllerWon = controllerWon;
		}
	}

	public class MsgCityCaptureOrDestroy : MessageToUI {
		public ID controllerId;
		public ID ownerId;
		public City city;
		public int goldTaken;
		public bool controllerWon;
		public Action onCapture;
		public Action onDestroy;

		public MsgCityCaptureOrDestroy(ID controllerId, ID ownerId, City city, bool controllerWon,
			Action onCapture = null, Action onDestroy = null) {
			this.controllerId = controllerId;
			this.ownerId = ownerId;
			this.city = city;
			this.goldTaken = city.goldOnDestruction;
			this.controllerWon = controllerWon;
			this.onCapture = onCapture;
			this.onDestroy = onDestroy;
		}
	}

	public class MsgCityRansacked : MessageToUI {
		public ID controllerId;
		public City city;
		public string barbTribe;
		public int goldLiberated;
		public BarbarianInteractions.Loss loss;
		public string lost; // the project or the walls that are gone

		public MsgCityRansacked(ID controllerId, City city, string barbTribe, int goldLiberated) {
			this.controllerId = controllerId;
			this.city = city;
			this.barbTribe = barbTribe;
			this.goldLiberated = goldLiberated;
		}
	}

	public class MsgCityRiotWarning : MessageToUI {
		public ID controllerId;
		public City city;

		public MsgCityRiotWarning(ID controllerId, City city) {
			this.controllerId = controllerId;
			this.city = city;
		}
	}

	public class MsgSelectGovernment : MessageToUI {
		public ID controllerId;

		public MsgSelectGovernment(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	public class MsgCivilizationDestroyed : MessageToUI {
		public ID controllerId;
		public Civilization civilization;

		public MsgCivilizationDestroyed(ID controllerId, Civilization civ) {
			this.controllerId = controllerId;
			this.civilization = civ;
		}
	}

	// A computer player came back (see Respawn).
	public class MsgCivilizationReborn : MessageToUI {
		public ID controllerId;
		public Civilization civilization;
		public Tile location;

		public MsgCivilizationReborn(ID controllerId, Civilization civ, Tile location) {
			this.controllerId = controllerId;
			this.civilization = civ;
			this.location = location;
		}
	}

	public class MsgPlayerDefeated : MessageToUI {
		public ID playerId;

		public MsgPlayerDefeated(ID playerId) {
			this.playerId = playerId;
		}
	}

	public class MsgCityCreated : MessageToUI {
		public City city;

		public MsgCityCreated(City city) {
			this.city = city;
		}
	}

	public class MsgProductionHurried(City city) : MessageToUI {
		public City City { get; } = city;
	}

	public class MsgDisplayHurryProductionPopup : MessageToUI {
		public City city;
		public City.HurryProductionDetails details;

		public MsgDisplayHurryProductionPopup(City c, City.HurryProductionDetails d) {
			city = c;
			details = d;
		}
	}

	public class MsgDisplayStopWorkerActionPopup : MessageToUI {
		public MapUnit worker;
		public Terraform workerJob;
		public float turnsLeft;

		public MsgDisplayStopWorkerActionPopup(MapUnit worker, Terraform workerJob, float turnsLeft) {
			this.worker = worker;
			this.workerJob = workerJob;
			this.turnsLeft = turnsLeft;
		}
	}

	public class MsgShowCityScreen : MessageToUI {
		public City city;

		public MsgShowCityScreen(City city) {
			this.city = city;
		}
	}

	public class MsgBarbarianCampDispersed : MessageToUI {
		public ID controllerId;
		public int goldEarned;
		public string tribe; // null for a camp without one

		public MsgBarbarianCampDispersed(ID controllerId, int goldEarned) {
			this.controllerId = controllerId;
			this.goldEarned = goldEarned;
		}
	}

	public class MsgGoldenAgeStarted : MessageToUI {
		public ID controllerId;

		public MsgGoldenAgeStarted(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	// A military great leader was born on the tile, or a scientific leader
	// in the capital.
	public class MsgGreatLeaderAppeared : MessageToUI {
		public ID controllerId;
		public string leaderName;
		public Tile location;
		public bool scientific;

		public MsgGreatLeaderAppeared(ID controllerId, string leaderName, Tile location, bool scientific = false) {
			this.controllerId = controllerId;
			this.leaderName = leaderName;
			this.location = location;
			this.scientific = scientific;
		}
	}

	// The player's unit won a battle and enslaved the loser.
	public class MsgUnitEnslaved : MessageToUI {
		public ID controllerId;
		public string captorName;
		public string slaveName;
		public Tile location;

		public MsgUnitEnslaved(ID controllerId, string captorName, string slaveName, Tile location) {
			this.controllerId = controllerId;
			this.captorName = captorName;
			this.slaveName = slaveName;
			this.location = location;
		}
	}

	// A city defected to another civilization because of its culture: one
	// message to the player who lost it, one to the player who gained it.
	public class MsgCityFlipped : MessageToUI {
		public ID controllerId;
		public string cityName;
		public string otherCivName;
		public Tile location;
		public bool gained;

		public MsgCityFlipped(ID controllerId, string cityName, string otherCivName, Tile location, bool gained) {
			this.controllerId = controllerId;
			this.cityName = cityName;
			this.otherCivName = otherCivName;
			this.location = location;
			this.gained = gained;
		}
	}

	// A city wants to leave its owner for the human's civilization, which may
	// turn it down; it answers with MsgCityWantsToJoinAnswer (see CultureFlip).
	public class MsgCityWantsToJoin(Player humanPlayer, City city) : MessageToUI {
		public readonly Player humanPlayer = humanPlayer;
		public readonly string cityName = city.name;
		public readonly Tile location = city.location;
		public readonly List<string> wonders = city.constructed_buildings
			.Where(b => b.building.IsGreatWonder()).Select(b => b.building.name).ToList();
	}

	// A city of the human's rose up to join another civilization, which turned
	// it down.
	public class MsgCityFlipRefused(ID controllerId, string cityName, string otherCivName, Tile location) : MessageToUI {
		public readonly ID controllerId = controllerId;
		public readonly string cityName = cityName;
		public readonly string otherCivName = otherCivName;
		public readonly Tile location = location;
	}

	// A ship that ended its turn where it could sink was lost, with
	// everything it carried.
	public class MsgUnitLostAtSea : MessageToUI {
		public ID controllerId;
		public string unitName;
		public Tile location;

		public MsgUnitLostAtSea(ID controllerId, string unitName, Tile location) {
			this.controllerId = controllerId;
			this.unitName = unitName;
			this.location = location;
		}
	}

	public class MsgScienceAgeStarted : MessageToUI {
		public ID controllerId;

		public MsgScienceAgeStarted(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	public class MsgScienceAgeEnded : MessageToUI {
		public ID controllerId;

		public MsgScienceAgeEnded(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	public class MsgGoldenAgeEnded : MessageToUI {
		public ID controllerId;

		public MsgGoldenAgeEnded(ID controllerId) {
			this.controllerId = controllerId;
		}
	}

	public class MsgGoodyHutPopped : MessageToUI {
		public ID controllerId;
		public Tile location;
		public string outcome;
		public string message;

		public Tech technology;

		public MsgGoodyHutPopped(ID controllerId, Tile location, string outcome, string message, Tech technology = null) {
			this.technology = technology;
			this.controllerId = controllerId;
			this.location = location;
			this.outcome = outcome;
			this.message = message;
		}
	}

	// Squares whose terrain changed, as global warming changes them: their
	// pictures must be drawn again.
	public class MsgTerrainChanged : MessageToUI {
		public List<Tile> tiles;

		public MsgTerrainChanged(List<Tile> tiles) {
			this.tiles = tiles;
		}
	}

	// Clients without a dedicated celebration still get the normal notice.
	public class MsgWonderCompleted(City city, Building wonder) : MsgShowTemporaryPopup(
			city.owner.id, Translation.TrFormat("{0} built {1}.", city.name, Translation.Tr(wonder.name)), city.location) {
		public readonly string cityName = city.name;
		public readonly Building building = wonder;
	}

	// A rival is at work on a great wonder: its own type, since the player can
	// switch these off.
	public class MsgWonderStarted(ID receiver, string message, Tile location) : MsgShowTemporaryPopup(receiver, message, location);

	// The time limit is near (see WorldNews).
	public class MsgFinalYears(ID controllerId, int turnsLeft) : MessageToUI {
		public readonly ID controllerId = controllerId;
		public readonly int turnsLeft = turnsLeft;
	}

	public class MsgShowTemporaryPopup : MessageToUI {
		public ID controllerId;
		public string message;
		public Tile location;

		public MsgShowTemporaryPopup(ID receiver, string message, Tile location) {
			this.controllerId = receiver;
			this.message = message;
			this.location = location;
		}
	}

	// An AI cancelled an agreement with a human whose term was up.
	// Deals over turns between the human and another civ have run their
	// course (see Trade.ExpireDeals); the deals are the human's side of them.
	public class MsgDealsEnded(Player humanPlayer, Player partner, List<MultiTurnDeal> deals) : MessageToUI {
		public Player humanPlayer = humanPlayer;
		public Player partner = partner;
		public List<MultiTurnDeal> deals = deals;
	}

	public class MsgAgreementCancelled : MessageToUI {
		public Player aiPlayer;
		public Player humanPlayer;
		public TradeOffer agreement;

		public MsgAgreementCancelled(Player aiPlayer, Player humanPlayer, TradeOffer agreement) {
			this.aiPlayer = aiPlayer;
			this.humanPlayer = humanPlayer;
			this.agreement = agreement;
		}
	}

	// The human owns the United Nations and may call an election; it answers
	// with MsgUNCallElectionAnswer (see UnitedNations).
	public class MsgUNCallElection(Player humanPlayer) : MessageToUI {
		public readonly Player humanPlayer = humanPlayer;
	}

	// The human votes in a United Nations election, answering with
	// MsgUNVoteAnswer.
	public class MsgUNVote(Player humanPlayer, List<Player> candidates) : MessageToUI {
		public readonly Player humanPlayer = humanPlayer;
		public readonly List<Player> candidates = candidates;
	}

	public class MsgUNElectionResult(Player humanPlayer, UnitedNations.Election election) : MessageToUI {
		public readonly Player humanPlayer = humanPlayer;
		public readonly UnitedNations.Election election = election;
	}

	// The human caught the agents of another civilization (see Espionage).
	public class MsgEspionageIncident : MessageToUI {
		public Player actor;
		public Player humanPlayer;
		public Espionage.Mission mission;

		public MsgEspionageIncident(Player actor, Player humanPlayer, Espionage.Mission mission) {
			this.actor = actor;
			this.humanPlayer = humanPlayer;
			this.mission = mission;
		}
	}

	// An AI asks a human to withdraw troops from its territory; the human
	// answers with MsgLeaveTerritoryAnswer.
	public class MsgLeaveTerritoryDemand : MessageToUI {
		public Player aiPlayer;
		public Player humanPlayer;
		public Tile location;

		public bool repeated;

		public MsgLeaveTerritoryDemand(Player aiPlayer, Player humanPlayer, Tile location, bool repeated) {
			this.repeated = repeated;
			this.aiPlayer = aiPlayer;
			this.humanPlayer = humanPlayer;
			this.location = location;
		}
	}

	// An AI demands tribute from a human, who answers with MsgTributeAnswer.
	public class MsgTributeDemand : MessageToUI {
		public Player aiPlayer;
		public Player humanPlayer;
		public TradeOffer demand;

		public MsgTributeDemand(Player aiPlayer, Player humanPlayer, TradeOffer demand) {
			this.aiPlayer = aiPlayer;
			this.humanPlayer = humanPlayer;
			this.demand = demand;
		}
	}

	public class MsgShowTradeOffer : MessageToUI {
		public Player aiPlayer;
		public Player humanPlayer;
		public TradeOffer aiWant;
		public TradeOffer aiGive;
		// What the AI says first, in English (the UI translates it), or null.
		public string greeting;

		public MsgShowTradeOffer(Player aiPlayer, Player humanPlayer, TradeOffer aiWant, TradeOffer aiGive, string greeting = null) {
			this.aiPlayer = aiPlayer;
			this.humanPlayer = humanPlayer;
			this.aiWant = aiWant;
			this.aiGive = aiGive;
			this.greeting = greeting;
		}
	}

	public class MsgUnitMoved : MessageToUI {
		public MapUnit Unit;
		public MsgUnitMoved(MapUnit unit) {
			this.Unit = unit;
		}
	}

	public class MsgSelectTransport : MessageToUI {
		public MapUnit unit;
		public MsgSelectTransport(MapUnit unit) {
			this.unit = unit;
		}
	}

	public class MsgTransportUnloaded : MessageToUI {
		public MapUnit Unit;
		public MsgTransportUnloaded(MapUnit unit) {
			this.Unit = unit;
		}
	}

	public class MsgDisplayAbandonCityPopup : MessageToUI {
		public City city;
		public MsgDisplayAbandonCityPopup(City city) {
			this.city = city;
		}
	}

	public class MsgDisbandUnitConfirmation : MessageToUI {
		public MapUnit mapUnit;
		public MsgDisbandUnitConfirmation(MapUnit mapUnit) {
			this.mapUnit = mapUnit;
		}
	}

	public class MsgReplaceTerrainImprovementConfirmation(MapUnit worker, TerrainImprovement improvement, Terraform terraform) : MessageToUI {
		public readonly TerrainImprovement terrainImprovement = improvement;
		private readonly MsgStartWorkerJob order = new(worker, terraform, improvement);
		public void Confirm() => order.send();
	}

	// A civ finished a spaceship part (see SpaceRace).
	public class MsgSpaceshipPartBuilt(Player builder, City city, Building part) : MessageToUI {
		public readonly Player builder = builder;
		public readonly City city = city;
		public readonly Building part = part;
	}

	// The conqueror of a capital destroyed the spaceship on its launch pad.
	public class MsgSpaceshipDestroyed(Player victim, Player conqueror) : MessageToUI {
		public readonly Player victim = victim;
		public readonly Player conqueror = conqueror;
	}

	public class MsgVictory : MessageToUI {
		public Player winner;
		public IVictory victory;
		// The winner and, in a coalition game, its allies.
		public List<Player> winners;

		public MsgVictory(Player winner, IVictory victory, List<Player> winners = null) {
			this.winner = winner;
			this.victory = victory;
			this.winners = winners ?? [winner];
		}
	}
}
