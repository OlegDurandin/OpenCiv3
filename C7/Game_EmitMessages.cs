using System;
using System.Collections.Generic;
using System.Linq;
using C7.UIElements;
using C7.UIElements.Popups;
using C7Engine;
using C7GameData;
using Godot;
using static AdvisorHead;
using static Localization;

public partial class Game {
	public void EmitDawnOfCivilizationSignal(MsgNewGame msg) {
		var message = "PLACEHOLDER MSG";
		var delimiter = Tr(" and ");
		var links = new List<Action>();
		string Link(string label, Func<CodexPopup> open) {
			links.Add(() => popupOverlay.ShowMessageHelp(interactablePopUpController, open));
			return $"[url={links.Count - 1}][color=Blue]{label}[/color][/url]";
		}
		EngineStorage.ReadGameData(data => {
			var controller = data.players.First(p => p.id == msg.controllerId);
			var year = data.timeOptions.GetDisplayTime(data.turn);
			var knownTechs = controller.knownTechs;

			var traits = string.Join(delimiter, controller.civilization.traits.Select(
				trait => Link(TraitName(trait), () => new CodexPopup { InitialTrait = trait })));

			var techs = string.Join(delimiter, knownTechs.Select(techId => data.techs.First(t => t.id == techId)).Select(
				tech => Link(TrName(tech.Name), () => new CodexPopup { InitialTechnology = tech.id })));

			var king = $"[b]{TrName(controller.civilization.leader)}[/b]";

			message = TrFormat("It is the year {0}. Your ancestors were nomads. " +
					  "But over the generations your people have learned the secrets of [i]farming," +
					  " road-building[/i], and [i]irrigation[/i], and they are ready to settle down." +
					  "\n\n{1}, your people are {2} and have recently mastered {3}." +
					  "\n\nThe people have vested [i]absolute power[/i] in you, trusting that you can build a Civilization to stand the test of time!",
					  year, king, traits, techs);
		});

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Dawn of Civilization"),
				message,
				Advisor.None,
				Mood.None,
				630,
				margins: new Margins(top: 50)
			) { linkActions = links }
		));
	}

	private static string TraitName(Civilization.Trait trait) {
		return trait switch {
			Civilization.Trait.Militaristic => Localization.Tr("Militaristic"),
			Civilization.Trait.Commercial => Localization.Tr("Commercial"),
			Civilization.Trait.Expansionist => Localization.Tr("Expansionist"),
			Civilization.Trait.Scientific => Localization.Tr("Scientific"),
			Civilization.Trait.Religious => Localization.Tr("Religious"),
			Civilization.Trait.Industrious => Localization.Tr("Industrious"),
			Civilization.Trait.Agricultural => Localization.Tr("Agricultural"),
			Civilization.Trait.Seafaring => Localization.Tr("Seafaring"),
			_ => trait.ToString(),
		};
	}

	public void EmitGameMainMenuSignal() {
		var options = new List<ButtonAction>();

		var mapBtn = new ButtonAction() {
			message = Tr("Map"),
			action = () => EmitMapMenuSignal(),
		};
		options.Add(mapBtn);

		var loadGameBtn = new ButtonAction() {
			message = Tr("Load Game (Ctrl-L)"),
			action = () => OnLoadGame(),
		};
		options.Add(loadGameBtn);

		// TODO: add New Game option. This seems to do exactly the same as Retire in the original game

		var preferencesBtn = new ButtonAction() {
			message = Tr("Preferences (Ctrl-P)"),
			action = () => OnOpenPreferences(),
		};
		options.Add(preferencesBtn);

		var retireBtn = new ButtonAction() {
			message = Tr("Retire (Ctrl-Q)"),
			action = () => EmitRetireConfirmationSignal(),
		};
		if (!TouchUI.Enabled) options.Add(retireBtn);

		var saveBtn = new ButtonAction() {
			message = Tr("Save Game (Ctrl-S)"),
			action = () => OnSaveGame(),
		};
		options.Add(saveBtn);

		var quitBtn = new ButtonAction() {
			message = TouchUI.Enabled ? Tr("Return to the main menu") : Tr("Quit Game (ESC)"),
			action = () => {
				// Let the previous popup finish closing before reusing its controls.
				if (TouchUI.Enabled) Callable.From(EmitQuitGameSignal).CallDeferred();
				else EmitQuitGameSignal();
			},
		};
		options.Add(quitBtn);

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Main Menu"),
				null,
				options,
				Advisor.None,
				Mood.None,
				hSize: 350,
				margins: new Margins(top: 100)
			) { ActivateOnTap = TouchUI.Enabled }
		));
	}

	public void EmitRetireConfirmationSignal() {
		if (TouchUI.Enabled) {
			EmitQuitGameSignal();
			return;
		}
		var message = Tr("Retire from this game? All progress since your last save will be lost.");

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Do you want to retire?"),
				message,
				Advisor.None,
				Mood.None,
				Tr("Yes, retire from this game"),
				Tr("No, let me keep playing"),
				() => OnRetire(),
				hSize: 500
			)
		));
	}

	public void EmitDiplomacyPopUpSignal() {
		var options = new List<ButtonAction>();

		EngineStorage.ReadGameData(data => {
			var allPlayers = data.players;
			var buttons = new List<ButtonAction>();
			foreach (KeyValuePair<ID, PlayerRelationship> kvp in controller.playerRelationships) {
				string noun = TrNoun(allPlayers.Find(x => x.id == kvp.Key).civilization);

				var btn = new ButtonAction() {
					message = kvp.Value.AtWar() ? TrFormat("{0} (at War)", noun) : TrFormat("{0} (at Peace)", noun),
					action = () => {
                        // EmitSignal(PopupOverlay.SignalName.HidePopup);
                        OnDiplomacySelected(new ParameterWrapper<ID>(kvp.Key));
                        // EmitSignal(PopupOverlay.SignalName.DiplomacySelection, new ParameterWrapper<ID>(kvp.Key));
                    }
				};
				buttons.Add(btn);
			}
			options = buttons;
		});


		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Pick the civilization..."),
				null,
				options,
				Advisor.None,
				Mood.None,
				hSize: 550,
				margins: new Margins(top: 150)
			)
		));
	}

	public void EmitScienceGuidanceSignal() {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Science Advisor"),
				TrFormat("{0}, our wise men need guidance. What shall we research?", RulerTitleOf(controller)),
				Advisor.Science,
				Mood.Sad,
				350
			)
		));
	}

	public void EmitGoldenAgeStartedSignal() {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Domestic Advisor"),
				Tr("Our civilization has entered a Golden Age!"),
				Advisor.Domestic,
				Mood.Happy,
				350
			)
		));
	}

	public void EmitGoldenAgeEndedSignal() {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Domestic Advisor"),
				Tr("Our Golden Age has ended, so says our analysis."),
				Advisor.Domestic,
				Mood.Sad,
				350
			)
		));
	}

	public void EmitScienceAgeSignal(bool started) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Science Advisor"),
				started ? Tr("Our civilization has entered an Age of Science!") : Tr("Our Age of Science has ended."),
				Advisor.Science,
				started ? Mood.Happy : Mood.Sad,
				350
			)
		));
	}

	public void EmitConfirmStopWorkerActionSignal(MsgDisplayStopWorkerActionPopup msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				TrPlural("This worker has been ordered to {1} and will be done in {0} turn.\nDo you want them to stop?",
					"This worker has been ordered to {1} and will be done in {0} turns.\nDo you want them to stop?",
					(int)Math.Ceiling(msg.turnsLeft), Tr(C7Action.ToTooltip(msg.workerJob.UIAction))),
				Advisor.Domestic,
				Mood.Happy,
				Tr("Yes, there is more important work to do!"),
				Tr("No, carry on."),
				() => {
					new MsgDoStopWorkerAction(msg.worker).send();
				},
				hSize: 350
			)
		));
	}

	public void EmitHurryProductionSignal(MsgDisplayHurryProductionPopup msg) {
		if (msg.city.owner != controller) return;
		if (msg.details.errorMessage != null) {
			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(
					controller.id,
					Tr("Domestic Advisor"),
					msg.details.errorMessage,
					Advisor.Domestic,
					Mood.Sad,
					hSize: 300
				)
			));
			return;
		}

		string yesText = Tr("Yes");
		string noText = Tr("No");
		var mood = Mood.Sad;
		if (msg.details.hurryProductionType == Government.HurryProductionType.ForcedLabor) {
			yesText = Tr("It's that important. Get out my whip!");
			noText = Tr("Never mind.");
		}
		if (msg.details.hurryProductionType == Government.HurryProductionType.PaidLabor) {
			yesText = Tr("Don't argue with me. Start counting!");
			noText = Tr("Oh, I see. Never mind..");
			mood = Mood.Surprised;
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				msg.details.costMessage,
				Advisor.Domestic,
				mood,
				yesText,
				noText,
				() => {
					new MsgDoHurryProduction(msg.city, controller, msg.details).send();
				},
				hSize: TouchUI.Enabled ? 420 : 350
			) { ActivateOnTap = TouchUI.Enabled, OptionMinHeight = TouchUI.Enabled ? 46 : 0 }
		));
	}

	private void EmitFinalYears(MsgFinalYears msg) {
		if (msg.controllerId != controller.id || EngineStorage.gameData.observerMode) return;
		var time = EngineStorage.gameData.timeOptions;
		string end = time.GetDisplayTime(time.turnLimit);
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(controller.id, Tr("The end of the game"),
				msg.turnsLeft == 1 ? TrFormat("This is the last turn of your reign! The game ends in {0}.", end)
					: TrPlural("{0} turn is left: the game ends in {1}.", "{0} turns are left: the game ends in {1}.", msg.turnsLeft, end),
				Advisor.Domestic, Mood.Surprised)));
		InterestingEvent();
	}

	internal void OfferBuildingSale(City city, Building building, Action sold) {
		var data = EngineStorage.gameData;
		var refusal = BuildingSales.WhyNot(data, controller, city, building);
		if (refusal != BuildingSales.Refusal.None) {
			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(controller.id, Tr("Domestic Advisor"), refusal switch {
					BuildingSales.Refusal.NotOurs => Tr("Only what the city built itself can be sold, not what a wonder provides."),
					BuildingSales.Refusal.NotForSale => TrFormat("{0} can't be sold.", TrName(building.name)),
					BuildingSales.Refusal.Needed => TrFormat("{0} can't be sold while another building depends on it.", TrName(building.name)),
					_ => Tr("This city has already sold a building this turn."),
				}, Advisor.Domestic, Mood.Sad)));
			return;
		}
		int gold = BuildingSales.Price(controller, building);
		int shields = BuildingSales.RecycledShields(data, city, building);
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				TrName(building.name),
				shields > 0 ? TrFormat("Sell this building for {0} gold and {1} shields?", gold, shields)
					: TrFormat("Sell this building for {0} gold?", gold),
				Advisor.Domestic,
				Mood.Sad,
				Tr("Of course!"),
				Tr("No, I need to think about it."),
				() => {
					if (CurrentState == GameState.PlayerTurn && BuildingSales.Sell(EngineStorage.gameData, controller, city, building)) sold();
				},
				hSize: TouchUI.Enabled ? 420 : 350
			) { ActivateOnTap = TouchUI.Enabled, OptionMinHeight = TouchUI.Enabled ? 46 : 0 }
		));
	}

	private void EmitConfirmCancelAgreementSignal(MsgConfirmCancelAgreement msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Foreign Advisor"),
				msg.message,
				Advisor.Foreign,
				Mood.Sad,
				Tr("Yes, cancel it."),
				Tr("No, let it stand."),
				msg.onConfirm
			) { ActivateOnTap = TouchUI.Enabled, OptionMinHeight = TouchUI.Enabled ? 46 : 0 }
		));
	}

	public void EmitCityRansackedSignal(MsgCityRansacked msg) {
		string tribe = Tr(msg.barbTribe);
		var ransacked = $"[url=no idea][color=Blue]{Tr("ransacked")}[/color][/url]";
		var message = TrFormat("{0} was {1} by {2} tribe! They have carried away {3} gold!\nWe [i]must build[/i] our military!",
			msg.city.name, ransacked, tribe, msg.goldLiberated);
		message = msg.loss switch {
			BarbarianInteractions.Loss.Production => TrFormat("{0} was {1} by {2} tribe! All work on {3} has been destroyed!",
				msg.city.name, ransacked, tribe, Tr(msg.lost ?? "")),
			BarbarianInteractions.Loss.Population => TrFormat("{0} was {1} by {2} tribe! Some of the citizens are dead!",
				msg.city.name, ransacked, tribe),
			BarbarianInteractions.Loss.Walls => TrFormat("{0} was {1} by {2} tribe! They have destroyed its defenses: {3}!",
				msg.city.name, ransacked, tribe, Tr(msg.lost)),
			_ => message,
		};

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				message,
				Advisor.Military,
				Mood.Angry,
				350
			)
		));
	}

	public void EmitBarbarianCampDispersedSignal(MsgBarbarianCampDispersed msg) {
		string message = msg.goldEarned > 0
			? TrFormat("We cleared a barbarian encampment and earned {0} gold!", msg.goldEarned)
			: Tr("We cleared a barbarian encampment!");
		if (msg.tribe != null)
			message = TrFormat("Barbarian encampment dispersed. Tribe: {0}. Gold earned: {1}.", Tr(msg.tribe), msg.goldEarned);

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				message,
				Advisor.Military,
				Mood.Happy,
				350
			)
		));
	}

	public void EmitGoodyHutPoppedSignal(MsgGoodyHutPopped msg) {
		// We only get a blocking modal for popping a tech
		if (msg.outcome != "tech") {
			TemporaryPopup.Show(this.mapView, this, msg.message, msg.location);
			// Give the player a moment to read it before moving to the next unit.
			unitSelector.HoldAutoselect(1.0);
			return;
		}

		if (msg.technology != null) {
			popupOverlay.ShowPopup(new VillageDiscovery(msg.technology, controller.EraIndex()), PopupOverlay.PopupCategory.Advisor);
			return;
		}

		// Custom rules may supply only a message.
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Science Advisor"),
				msg.message,
				Advisor.Science,
				Mood.Happy,
				350
			)
		));
	}

	public void EmitCivilizationDestroyedSignal(MsgCivilizationDestroyed msg) {
		var disposition = Mood.Sad;
		EngineStorage.ReadGameData(data => {
			var destroyedPlayer = data.players.First(p => p.civilization == msg.civilization);
			if (controller.IsAtPeaceWith(destroyedPlayer))
				disposition = Mood.Happy;
		});

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				TrFormat("The {0} have been destroyed.", TrNoun(msg.civilization)),
				Advisor.Military,
				disposition,
				350
			)
		));
	}

	public void EmitCivilizationRebornSignal(MsgCivilizationReborn msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				TrFormat("The {0} have been reborn.", TrNoun(msg.civilization)),
				Advisor.Military,
				Mood.Sad,
				350
			)
		));
	}

	private void EmitDefeatSignal(ID playerId) {
		EnterHallOfFame(null);
		ShowDefeatPopup();
	}

	private void ShowDefeatPopup() {
		var options = new List<ButtonAction>() {
			new ButtonAction() {
				message = Tr("Return to the main menu"),
				action = () => OnRetire()
			},
			new ButtonAction() {
				message = Tr("Show me the replay"),
				action = () => gameViews.ShowReplay(ShowDefeatPopup)
			},
			new ButtonAction() {
				message = Tr("Let the game play on without me"),
				action = () => ToggleObserverMode()
			}
		};

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Game Over"),
				TrFormat("The {0} have been destroyed.\nThis game is over.", TrNoun(controller.civilization)) + "\n\n",
				options,
				Advisor.Military,
				Mood.Sad,
				hSize: 600,
				margins: new Margins(top: 100)
			) { hasCancel = false }
		));
	}

	public void EmitCityRaisedSignal(MsgCityRaised msg) {
		Player attacker = null;
		Player defender = null;

		EngineStorage.ReadGameData(data => {
			attacker = data.players.First(p => p.id == msg.controllerId);
			defender = data.players.First(p => p.id == msg.ownerId);
		});

		var winningMessage = TrFormat(
			"Supreme Lord, once again our magnificent armies are victorious!\n" +
			"We have destroyed {0} and \"liberated\" {1} gold!",
			msg.city.name, msg.goldTaken);

		var winningMood = Mood.Happy;

		var losingMessage = TrFormat(
			"Terrible news, {3}!\n" +
			"The evil {0} have stolen [i]{1} gold[/i] from {2} and burned it to the ground!\n" +
			"They should pay dearly for this atrocity!",
			AdjectiveInSentence(attacker.civilization), msg.goldTaken, msg.city.name, RulerTitleOf(controller));

		var losingMood = Mood.Angry;

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				msg.controllerWon ? winningMessage : losingMessage,
				Advisor.Military,
				msg.controllerWon ? winningMood : losingMood,
				350
			)
		));
	}

	public void EmitCityCaptureOrDestroySignal(MsgCityCaptureOrDestroy msg) {
		if (!msg.controllerWon) {
			Player attacker = null;
			EngineStorage.ReadGameData(data => {
				attacker = data.players.First(p => p.id == msg.controllerId);
			});

			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(
					controller.id,
					Tr("Military Advisor"),
					TrFormat("Terrible news, {3}!\n" +
						"The evil {0} have captured {1} and stole [i]{2} gold[/i] from its vaults!\n" +
						"They should pay dearly for this atrocity!",
						AdjectiveInSentence(attacker.civilization), msg.city.name, msg.goldTaken, RulerTitleOf(controller)),
					Advisor.Military,
					Mood.Angry,
					350
				)
			));
			return;
		}

		// Our unit stands in the city, so it has to be settled: no cancel button.
		var options = new List<ButtonAction>() {
			new ButtonAction() {
				message = Tr("Great! Install a new governor."),
				action = msg.onCapture,
				pressed = true
			},
			new ButtonAction() {
				message = Tr("We don't want it. Raze the city!"),
				action = msg.onDestroy
			}
		};

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Military Advisor"),
				TrFormat("Master, once again our magnificent armies are victorious!\n" +
					"We captured {0} and \"liberated\" {1} gold.",
					msg.city.name, msg.goldTaken),
				options,
				Advisor.Military,
				Mood.Happy,
				hSize: 400
			) { hasCancel = false }
		));
	}

	// An AI demands tribute; the popup has no cancel button, as the AI waits
	// for the answer.
	private void EmitDealsEnded(MsgDealsEnded msg) {
		List<string> items = new();
		EngineStorage.ReadGameData(gameData => {
			foreach (MultiTurnDeal deal in msg.deals) {
				string what = deal.dealSubType == DealSubType.GoldPerTurn
					? TrFormat("{0} gold per turn", deal.goldPerTurn)
					: ForeignAdvisor.ResourceName(gameData, deal.resourcePerTurn);
				items.Add(deal.dealDetails == DealDetails.Outbound ? TrFormat("we gave {0}", what) : TrFormat("they gave {0}", what));
			}
		});
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("Our deals with {0} have run their course: {1}.", TrName(msg.partner.civilization.name), string.Join("; ", items)),
				Advisor.Foreign,
				Mood.Happy,
				400
			)
		));
	}

	private void EmitAgreementCancelled(MsgAgreementCancelled msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("The {0} have cancelled an agreement with us: {1}.", TrNoun(msg.aiPlayer.civilization), Diplomacy.AgreementLabel(msg.agreement)),
				Advisor.Foreign,
				Mood.Sad,
				400
			)
		));
	}

	private static string CandidateNames(IEnumerable<Player> candidates) {
		return string.Join(", ", candidates.Select(c => TrName(c.civilization.name)));
	}

	// A city has overthrown its rulers to join us: do we want it? The engine
	// waits for the answer, so there is no cancel button.
	private void EmitCityWantsToJoin(MsgCityWantsToJoin msg) {
		string text = TrFormat("The citizens of {0} have overthrown their rulers and wish to join our civilization! What is your will?", msg.cityName);
		if (msg.wonders.Count > 0) {
			text += " " + TrFormat("Wonders in the city: {0}.", string.Join(", ", msg.wonders.Select(w => TrName(w))));
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Military Advisor"),
				text,
				[
					new ButtonAction {
						message = Tr("Excellent! Appoint a new mayor."),
						action = () => new MsgCityWantsToJoinAnswer(true).send(),
						pressed = true
					},
					new ButtonAction {
						message = TrFormat("We don't need {0}.", msg.cityName),
						action = () => new MsgCityWantsToJoinAnswer(false).send()
					}
				],
				Advisor.Military,
				Mood.Happy
			) { hasCancel = false }
		));
	}

	// We own the United Nations: shall we call an election? The engine waits
	// for the answer, so there is no cancel button.
	private void EmitUNCallElection(MsgUNCallElection msg) {
		string candidates = "";
		EngineStorage.ReadGameData(data => candidates = CandidateNames(UnitedNations.Candidates(data)));
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("As the home of the United Nations, we may call an election for Secretary-General. Whoever wins the votes of most civilizations wins the game. Candidates: {0}. Shall we call it?",
					candidates),
				Advisor.Foreign,
				Mood.Happy,
				Tr("Call the election."),
				Tr("Not now."),
				yesAction: () => new MsgUNCallElectionAnswer(true).send(),
				noAction: () => new MsgUNCallElectionAnswer(false).send(),
				hasCancel: false
			)
		));
	}

	private void EmitUNVote(MsgUNVote msg) {
		// Abstaining comes first, as in Civ3, so a stray Enter elects no one.
		List<ButtonAction> options = msg.candidates
			.Select(c => new ButtonAction {
				message = TrName(c.civilization.name),
				action = () => new MsgUNVoteAnswer(c.id).send(),
			})
			.Prepend(new ButtonAction {
				message = Tr("We abstain."),
				action = () => new MsgUNVoteAnswer(null).send(),
			})
			.ToList();
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("United Nations"),
				Tr("The United Nations elects its Secretary-General. Whoever wins the votes of most civilizations wins the game. Whom do we vote for?"),
				options,
				Advisor.Foreign,
				Mood.Happy,
				hSize: 450
			) { hasCancel = false }
		));
	}

	private void EmitUNElectionResult(MsgUNElectionResult msg) {
		UnitedNations.Election election = msg.election;
		List<string> lines = election.candidates
			.Select(c => TrPlural("{1}: {0} vote", "{1}: {0} votes", election.VotesFor(c), TrName(c.civilization.name)))
			.ToList();
		int abstained = election.voters - election.votes.Count;
		if (abstained > 0) {
			lines.Add(TrPlural("{0} civilization abstained.", "{0} civilizations abstained.", abstained));
		}
		lines.Add(election.winner != null
			? TrFormat("The {0} lead the United Nations!", TrNoun(election.winner.civilization))
			: TrFormat("No one won the votes of a majority ({0}): the election is inconclusive.", election.voters / 2 + 1));
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("United Nations"),
				string.Join("\n", lines),
				Advisor.Foreign,
				election.winner == controller ? Mood.Happy : Mood.Sad,
				450
			)
		));
	}

	// As each part is completed, the spaceship display appears (manual
	// p. 174). Rivals the human knows are reported by the science advisor,
	// as in Civ3's SUMMARY_THEIR_SPACESHIP_PART.
	private void EmitSpaceshipPartBuilt(MsgSpaceshipPartBuilt msg) {
		if (EngineStorage.gameData.observerMode) {
			return;
		}
		if (msg.builder.id == controller.id) {
			TemporaryPopup.Show(mapView, this, TrFormat("{0} completed a spaceship part: {1}.", msg.city.name, Tr(msg.part.name)), msg.city.location);
			EmitSignal(SignalName.ShowGameView, C7Action.ShowSpaceRaceView);
			InterestingEvent();
			return;
		}
		if (!controller.playerRelationships.ContainsKey(msg.builder.id)) {
			return;
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Science Advisor"),
				TrFormat("The {0} have built a new spaceship part: {1}.", TrNoun(msg.builder.civilization), Tr(msg.part.name)),
				Advisor.Science,
				Mood.Surprised,
				400
			)
		));
	}

	// Civ3's LOSTSPACESHIP and DESTROYEDSPACESHIP.
	private void EmitSpaceshipDestroyed(MsgSpaceshipDestroyed msg) {
		string text;
		Mood mood;
		if (msg.victim.id == controller.id) {
			text = TrFormat("The {0} have destroyed our spaceship!", TrNoun(msg.conqueror.civilization));
			mood = Mood.Angry;
		} else if (msg.conqueror.id == controller.id) {
			text = TrFormat("We have destroyed the spaceship the {0} were building!", TrNoun(msg.victim.civilization));
			mood = Mood.Happy;
		} else {
			return;
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(controller.id, Tr("Science Advisor"), text, Advisor.Science, mood, 400)
		));
		InterestingEvent();
	}

	private void EmitEspionageIncident(MsgEspionageIncident msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("We caught agents of the {0} trying to carry out a mission against us: {1}!",
					TrNoun(msg.actor.civilization), EspionagePanel.MissionName(msg.mission)),
				Advisor.Foreign,
				Mood.Sad,
				400
			)
		));
	}

	private void EmitLeaveTerritoryDemand(MsgLeaveTerritoryDemand msg) {
		GameData gameData = EngineStorage.gameData;
		Player human = gameData.players.Find(p => p.id == controller.id);
		bool canDeclareWar = Treaties.CanThreatenWar(gameData, human, msg.aiPlayer);
		string leader = TrName(msg.aiPlayer.civilization.leader);
		string nation = TrNoun(msg.aiPlayer.civilization);
		string message = canDeclareWar
			? TrFormat("{0} of the {1} demands that we withdraw our troops from their territory, or declare war!", leader, nation)
			: TrFormat("{0} of the {1} demands that we withdraw our troops under the terms of our agreement.", leader, nation);
		if (msg.repeated) {
			message += "\n" + Tr("Our repeated border violations have damaged relations.");
		}

		List<ButtonAction> replies = new() {
			new() {
				message = LeaderLines.Reply("USERWILLRETREAT", msg.aiPlayer, human, gameData, Tr("We will withdraw them.")),
				pressed = true,
				action = () => new MsgLeaveTerritoryAnswer(true).send(),
			},
		};
		if (canDeclareWar) {
			replies.Add(new() {
				message = LeaderLines.Reply("USERWAR", msg.aiPlayer, human, gameData, Tr("Then it is war!")),
				action = () => new MsgLeaveTerritoryAnswer(false).send(),
			});
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(controller.id, Tr("Foreign Advisor"), message, Advisor.Foreign, Mood.Sad) {
				buttonActions = replies,
			}
		));
	}

	private void EmitTributeDemand(MsgTributeDemand msg) {
		var items = LeaderLines.Items(msg.demand);
		if (msg.demand.resources.Count > 0)
			items.Add(TrPlural("{0} turn", "{0} turns", Trade.DealDuration(EngineStorage.gameData)));

		GameData gameData = EngineStorage.gameData;
		Player human = gameData.players.Find(p => p.id == controller.id);
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("{0} of the {1} demands {2} from us. Give it to them, or face the consequences!",
					TrName(msg.aiPlayer.civilization.leader), TrNoun(msg.aiPlayer.civilization), string.Join(", ", items)),
				Advisor.Foreign,
				Mood.Sad,
				LeaderLines.Reply("USERWILLGIVETRIBUTE", msg.aiPlayer, human, gameData, Tr("Very well, take it.")),
				LeaderLines.Reply("USERWILLNOTGIVETRIBUTE", msg.aiPlayer, human, gameData, Tr("Never!")),
				yesAction: () => new MsgTributeAnswer(true).send(),
				noAction: () => new MsgTributeAnswer(false).send(),
				hasCancel: false
			)
		));
	}

	// A Russian game file capitalizes the adjective, which Russian doesn't do
	// in the middle of a sentence.
	private static string AdjectiveInSentence(Civilization civ) {
		string adjective = TrPeople(civ);
		return string.IsNullOrEmpty(adjective) || !TranslationServer.GetLocale().StartsWith("ru")
			? adjective : char.ToLower(adjective[0]) + adjective[1..];
	}

	private void EmitWarDeclarationNotificationSignal(MsgWarDeclarationNotification msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Military Advisor"),
				TrFormat("The {0} declared war on the {1}", TrNoun(msg.aggressor.civilization), TrNoun(msg.opponent.civilization)),
				Advisor.Military,
				Mood.Sad,
				400
			)
		));
	}

	private void EmitWarDeclarationConfirmationSignal(MsgWarDeclarationConfirmation msg) {
		Player aggressor = null;
		Player opponent = null;

		Action yesAction = null;
		// "I said [i]DO IT![/i]",
		string yesText = Tr("I said DO IT!");

		Action nosAction = null;
		string noText = Tr("No. You're right, perhaps we should re-consider.");

		var message = "PLACEHOLDER MSG";

		EngineStorage.ReadGameData(data => {
			aggressor = data.players.First(p => p.id == controller.id);
			opponent = data.players.First(p => p.id == msg.opponentId);

			var currentTurn = data.turn;

			message = TrFormat("{1}, this will cause war with the {0} people.\nAre you sure?", AdjectiveInSentence(opponent.civilization), RulerTitleOf(aggressor));

			yesAction = () => {
				aggressor.DeclareWarOn(opponent, currentTurn);
				msg.callback();
			};
		});

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Foreign Advisor"),
				message,
				Advisor.Foreign,
				Mood.Sad,
				yesText,
				noText,
				yesAction
			)
		));
	}

	private void EmitDiplomaticWarDeclarationConfirmationSignal(MsgWarDeclarationConfirmation msg) {
		Player aggressor = null;
		Player opponent = null;

		Action yesAction = null;
		// "I said [i]DO IT![/i]",
		string yesText = Tr("You 're right! They are scum!");

		Action nosAction = null;
		string noText = Tr("No. We should respect our neighbors.");

		var message = "PLACEHOLDER MSG";

		EngineStorage.ReadGameData(data => {
			aggressor = data.players.First(p => p.id == controller.id);
			opponent = data.players.First(p => p.id == msg.opponentId);

			var currentTurn = data.turn;

			message = Tr("Let us destroy them, sir!");

			yesAction = () => {
				aggressor.DeclareWarOn(opponent, currentTurn);
				msg.callback();
			};
		});

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Military Advisor"),
				message,
				Advisor.Military,
				Mood.Angry,
				yesText,
				noText,
				yesAction,
				hSize: 350,
				layoutPreset: Control.LayoutPreset.Center,
				margins: new Margins(top: -350, left: 650)
			)
		));
	}

	private void EmitRefuseContactSignal(MsgRefuseContact msg) {
		var noun = "Australians";
		EngineStorage.ReadGameData(data => {
			noun = TrNoun(data.players.First(p => p.id == msg.opponentId).civilization);
		});
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Foreign Advisor"),
				TrFormat("The {0} refused to acknowledge our envoy!", noun),
				Advisor.Foreign,
				Mood.Angry,
				350
			)
		));
	}

	private void EmitCityRiotWarningSignal(MsgCityRiotWarning msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				TrFormat("[i]{0}[/i] will riot! Are you sure you want to end your turn?", msg.city.name),
				Advisor.Domestic,
				Mood.Angry,
				Tr("Yes, let them riot!"),
				Tr("No, you are right, I will handle it."),
				yesAction: () => { DoActualEndTurn(); },
				hSize: 350
			)
		));
	}

	private void EmitSelectGovernmentSignal(MsgSelectGovernment msg) {

		var options = new List<ButtonAction>();

		EngineStorage.ReadGameData(data => {
			var player = data.players.First(p => p.id == msg.controllerId);
			var governments = player.GetAvailableGovernments(data);
			var buttons = new List<ButtonAction>();
			foreach (Government g in governments) {
				var btn = new ButtonAction() {
					message = TrName(g.name),
					action = () => {
						new SelectGovernmentMsg(player, g).send();
						new MsgUpdateUiAfterDomesticChange().send();
					}
				};
				buttons.Add(btn);
			}

			options = buttons;
		});

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Government Types"),
				Tr("Select a new government type."),
				options,
				Advisor.None,
				Mood.None,
				350,
				margins: new Margins(top: 100)
			) {
				ActivateOnTap = TouchUI.Enabled, hasCancel = false,
				OptionMinHeight = TouchUI.Enabled ? Math.Clamp(((int)GetViewport().GetVisibleRect().Size.Y - 300) / Math.Max(1, options.Count) - 5, 0, 44) : 0
			}
		));
	}

	private void EmitSelectTransportSignal(MsgSelectTransport msg) {

		EngineStorage.ReadGameData(data => {
			List<MapUnit> transports = msg.unit.GetTransportsToBoard(msg.unit.location);

			// The load hotkey works even when there is no transport here
			if (transports.Count == 0)
				return;

			// Nothing to choose from, load the unit right away
			if (transports.Count == 1) {
				new MsgLoadToTransport(msg.unit.id, transports[0].id).send();
				return;
			}

			List<ButtonAction> options = new List<ButtonAction>();

			// List out options
			foreach (MapUnit transport in transports) {
				int capacity = transport.unitType.capacity;
				int free = transport.FreeCapacity();
				var order = new MsgLoadToTransport(msg.unit.id, transport.id);
				options.Add(new ButtonAction() {
					message = TrFormat("{0} (Space available: {1}/{2})", transport.GetDisplayName(), free, capacity),
					action = order.send
				});
			}

			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new OptionsPopUp(
					controller.id,
					Tr("Transports"),
					TrFormat("Select a transport for the {0}.", msg.unit.GetDisplayName()),
					options,
					Advisor.None,
					Mood.None,
					hSize: 350,
					margins: new Margins(top: 100)
				)
			));
		});
	}

	private void EmitAlreadyInRevolutionSignal(MsgAlreadyInRevolution msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new InformationPopup(
				controller.id,
				Tr("Domestic Advisor"),
				TrFormat("{0}! We are already undergoing a revolt..!\n\nDid you take your medication?", RulerTitleOf(controller)),
				Advisor.Domestic,
				Mood.Angry,
				350
			)
		));
	}

	private void EmitDescendIntoAnarchySignal(MsgDescendIntoAnarchy msg) {
		EngineStorage.ReadGameData(data => {
			var player = data.players.First(p => p.id == msg.controllerId);
			EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
				new InformationPopup(
					controller.id,
					Tr("Domestic Advisor"),
					TrFormat("Our people are overthrowing our {0}. Our Civilization is descending into Anarchy!", TrName(msg.government.name)),
					Advisor.Domestic,
					Mood.Surprised,
					350
				)
			));
		});
	}

	private void ShowGovernments(Government[] unlocked = null) {
		var data = EngineStorage.gameData;
		var player = controller;
		if (data.observerMode) return;
		unlocked ??= governmentNotices.Collect(data, player);
		void Show(InteractablePopUp popup) => EmitSignal(SignalName.InteractivePopUp,
			new ParameterWrapper<InteractablePopUp>(popup));
		void Explain(string text) => Show(new InformationPopup(player.id, Tr("Government Types"), text,
			Advisor.Domestic, Mood.Happy, 480));

		if (GovernmentNotices.MustChoose(data, player)) {
			EmitSelectGovernmentSignal(new MsgSelectGovernment(player.id));
			return;
		}
		if (player.government.transitionType) {
			Explain(TrPlural("{0} turn of anarchy left", "{0} turns of anarchy left", player.inAnarchyUntilTurn - data.turn)
				+ "\n" + Tr("You will choose your government when anarchy ends."));
			return;
		}

		string Names(IEnumerable<Government> list) => string.Join(", ", list.Select(g => TrName(g.name)));
		var alternatives = GovernmentNotices.Alternatives(data, player);
		string message = TrFormat("Current government: {0}", TrName(player.government.name));
		bool canStart = GovernmentNotices.CanStart(data, player);
		bool invitation = canStart && unlocked.Length == 1 && alternatives.Contains(unlocked[0]);
		if (invitation)
			message = TrFormat("Our people are eager to try a new form of government, {0}! Shall we start a revolution?",
				TrName(unlocked[0].name)) + "\n\n" + message;
		else if (unlocked.Length > 0)
			message = TrFormat("New government unlocked: {0}", Names(unlocked)) + "\n" + message;
		var blocked = data.governments.Where(g => !g.transitionType && g != player.government
			&& player.HasTech(g.prerequisiteTech) && !alternatives.Contains(g)).ToArray();
		if (blocked.Length > 0)
			message += "\n" + TrFormat("Unavailable due to war weariness: {0}", Names(blocked));
		if (!canStart) {
			Explain(message + "\n\n" + Tr("No change of government is possible right now."));
			return;
		}

		if (!invitation || alternatives.Length > 1)
			message += "\n" + TrFormat("Available after revolution: {0}", Names(alternatives));
		message += "\n\n" + TrFormat("Revolution brings anarchy for up to {0} turns.", player.GetTurnsOfAnarchyForTransition(data, longest: true))
			+ " " + Tr("You will choose your government when anarchy ends.");
		if (unlocked.Length > 0) message += "\n\n" + Tr("Later, use Domestic Advisor → Change government.");
		string title = unlocked.Length > 0 ? Tr("Domestic Advisor") : Tr("Change government");
		Show(new ConfirmPopUp(player.id, title, message, Advisor.Domestic, Mood.Happy,
			Tr("Start revolution"), Tr("Not now."), yesAction: () => {
				if (!GovernmentNotices.CanStart(data, player)) return;
				announcingRevolution = true;
				new StartGovernmentTransitionMsg(player).send();
			}, waitBeforeYesCallback: false, waitBeforeNoCallback: false, hSize: 500) { ActivateOnTap = TouchUI.Enabled, OptionMinHeight = TouchUI.Enabled ? 44 : 0 });
	}

	private void EmitConfirmAbandonCitySignal(MsgDisplayAbandonCityPopup msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				TrFormat("Are you sure you want to abandon {0}?", msg.city.name),
				Advisor.Domestic,
				Mood.Angry,
				Tr("Yes, we don't want it anymore."),
				Tr("No. Sorry."),
				yesAction: () => {
					CityInteractions.DestroyCity(msg.city);
				},
				hSize: 350
			)
		));
	}

	// iPadOS keeps the app running. Use the same resume checkpoint as
	// suspension and never discard a turn silently if the write fails.
	private void ConfirmReturnToMenu(bool saveFailed = false) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id, Tr("Main Menu"),
				saveFailed ? Tr("The current turn could not be saved. Leave without saving?")
					: Tr("Save the current game and return to the main menu?"),
				Advisor.None, Mood.None,
				saveFailed ? Tr("Leave without saving") : Tr("Save and return to menu"),
				Tr("No, let me keep playing"),
				yesAction: () => Callable.From(() => {
					if (!IsInsideTree()) return;
					if (saveFailed || SaveForResume()) ReturnToMainMenu();
					else ConfirmReturnToMenu(saveFailed: true);
				}).CallDeferred(),
				waitBeforeYesCallback: false, waitBeforeNoCallback: false,
				hSize: 420, margins: new Margins(top: 100)
			) { ActivateOnTap = !saveFailed }
		));
	}

	private void EmitQuitGameSignal() {
		if (TouchUI.Enabled) {
			ConfirmReturnToMenu();
			return;
		}
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Oh No!"),
				Tr("Do you really want to quit?"),
				Advisor.None,
				Mood.None,
				Tr("Yes, immediately."),
				Tr("No, not really"),
				yesAction: () => {
					OnQuitTheGame();
				},
				hSize: 350,
				margins: new Margins(top: 100)
			)
		));
	}

	private void EmitNameCitySignal(MsgNameCity msg) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new TextInputPopUp(
				controller.id,
				Tr("Name this town?"),
				Tr("Name:"),
				msg.nextCityName,
				callback: msg.Confirm,
				Advisor.Culture,
				Mood.Happy,
				hSize: 550
			)
		));
	}

	internal void AskCityName(City city) {
		if (city.owner != controller) return;
		AskName(Tr("Rename the city?"), city.name, Advisor.Culture,
			name => new MsgRenameCity(city.id, controller.id, name).send());
	}

	internal void AskUnitName(MapUnit unit) {
		if (unit == MapUnit.NONE || unit.owner != controller) return;
		AskName(Tr("Rename the unit?"), Localization.Tr(unit.name), Advisor.Military,
			name => new MsgRenameUnit(unit.id, controller.id, name).send());
	}

	private void AskName(string question, string current, Advisor advisor, System.Action<string> rename) {
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new TextInputPopUp(controller.id, question, Tr("Name:"), current, rename, advisor, Mood.Happy)));
	}

	private void EmitTerrainImprovementReplacementConfirmationSignal(MsgReplaceTerrainImprovementConfirmation msg) {
		var message = TrFormat("A previous terrain enhancement ({0}) will be replaced \nby this operation. Do you wish to continue?",
			Tr(msg.terrainImprovement.key.Capitalize()));

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				message,
				Advisor.Domestic,
				Mood.Sad,
				Tr("Do as I say!"),
				Tr("No, don't let all that hard work go to waste."),
				msg.Confirm,
				hSize: 500
			)
		));
	}

	private void ConfirmMobilization() {
		var player = controller;
		if (!player.CanMobilizeEconomy()) return;
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(player.id, Tr("Domestic Advisor"),
				Tr("Mobilize for war? Military units gain extra shields. Culture is halved and civilian construction is restricted until you sign peace or an enemy is defeated."),
				Advisor.Domestic, Mood.Surprised, Tr("Mobilize"), Tr("Cancel"),
				() => new ActionToEngineMsg(() => {
					if (EngineStorage.gameData.GetPlayer(player.id) == player && player.MobilizeEconomy())
						new MsgUpdateUiAfterDomesticChange().send();
				}).send(), hSize: 540)));
	}

	private void ConfirmSacrifice(MapUnit captive) {
		int culture = Sacrifice.Culture(captive);
		if (culture <= 0 || captive.owner != controller) return;
		var city = captive.location.cityAtTile;
		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(controller.id, Tr("Domestic Advisor"),
				TrFormat("Sacrifice {0} in {1} for {2} culture?", TrName(captive.name), city.name, culture),
				Advisor.Domestic, Mood.Surprised, Tr("Sacrifice"), Tr("Cancel"),
				() => new ActionToEngineMsg(() => Sacrifice.Execute(captive, city, culture)).send(),
				hSize: 500)));
	}

	private void EmitDisbandUnitConfirmationSignal(MsgDisbandUnitConfirmation msg) {
		var message = TrFormat("Disband {0}? Pardon me but these are OUR people.\nDo you really want to disband them?", TrName(msg.mapUnit.name));

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new ConfirmPopUp(
				controller.id,
				Tr("Domestic Advisor"),
				message,
				Advisor.Domestic,
				Mood.Surprised,
				Tr("Yes, we need to!"),
				Tr("No. Maybe you are right, advisor."),
				() => {
					new ActionToEngineMsg(async () => await CurrentlySelectedUnit.Disband()).send();
				},
				hSize: 500
			)
		));
	}

	private void EmitVictorySignal(MsgVictory msg) {
		EnterHallOfFame(msg.victory);
		ShowVictoryPopup(msg);
	}

	private void ShowVictoryPopup(MsgVictory msg) {
		bool coalition = msg.winners.Count > 1 && msg.winner.alliance != null;
		var endMsg = (coalition
			? TrFormat("The {0} coalition ({1}) has won a {2} victory!\nThis game is over: No further score will be entered.",
				msg.winner.alliance.name, string.Join(", ", msg.winners.Select(w => TrNoun(w.civilization))), Tr(msg.victory.Header()))
			: TrFormat("The {0} have won a {1} victory!\nThis game is over: No further score will be entered.",
				TrNoun(msg.winner.civilization), Tr(msg.victory.Header()))) + "\n\n";

		var continueMessage = controller.defeated
			? Tr("Wait, lemme just see how it plays out for a couple of more turns...")
			: Tr("Wait, lemme just play a couple of more turns...");

		var options = new List<ButtonAction> {
			new ButtonAction() {
				message = Tr("Good! I’m Done!"),
				action = () => OnRetire()
			},
			new ButtonAction() {
				message = Tr("Show me the replay"),
				action = () => gameViews.ShowReplay(() => ShowVictoryPopup(msg))
			},
			new ButtonAction() {
				message = continueMessage
			}
		};

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				msg.winners.Any(w => w.id == controller.id) ? Tr("You Win!") : Tr("Game Over"),
				endMsg,
				options,
				Advisor.None,
				Mood.None,
				hSize: 600,
				margins: new Margins(top: 100)
			)
		));
	}

	public void EmitMapMenuSignal(int selectedOption = 0) {
		List<ButtonAction> options = new List<ButtonAction>();

		bool gridVisible = mapView != null ? mapView.gridLayer.visible : PreferencesSettings.GetShowGrid();
		options.Add(CreateMapMenuToggle(
			0,
			selectedOption,
			gridVisible ? Tr("Show Grid (Ctrl-G): On") : Tr("Show Grid (Ctrl-G): Off"),
			() => {
				if (mapView != null) {
					bool newValue = !mapView.gridLayer.visible;
					mapView.gridLayer.visible = newValue;
					PreferencesSettings.SetShowGrid(newValue);
				} else {
					bool newValue = !PreferencesSettings.GetShowGrid();
					PreferencesSettings.SetShowGrid(newValue);
				}
			}));

		options.Add(CreateMapMenuToggle(
			1,
			selectedOption,
			Tr("Center Screen (C)"),
			CenterScreenOnActiveUnit));

		options.Add(CreateMapMenuToggle(
			2,
			selectedOption,
			CleanMapSettings.Enabled ? Tr("Clean Map (Ctrl+Shift+M): On") : Tr("Clean Map (Ctrl+Shift+M): Off"),
			ToggleCleanMap));

		var cleanMapPreferencesBtn = new ButtonAction() {
			message = Tr("Clean Map Preferences (Ctrl+Shift+N)"),
			action = () => EmitCleanMapPreferencesSignal(),
		};
		options.Add(cleanMapPreferencesBtn);

		int zoomPercent = mapView != null ? Mathf.RoundToInt(mapView.cameraZoom * 100) : 100;
		options.Add(CreateMapMenuToggle(
			4,
			selectedOption,
			TrFormat("Zoom (Z): {0}%", zoomPercent),
			ToggleCameraZoom));

		var worldSettingsBtn = new ButtonAction() {
			message = Tr("View World Settings"),
			action = () => EmitWorldSettingsSignal(),
		};
		options.Add(worldSettingsBtn);

		var backBtn = new ButtonAction() {
			message = Tr("Back"),
			action = () => EmitGameMainMenuSignal(),
		};
		options.Add(backBtn);

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Map Options"),
				null,
				options,
				Advisor.None,
				Mood.None,
				hSize: 400,
				margins: new Margins(top: 100)
			)
		));
	}

	private ButtonAction CreateMapMenuToggle(int optionIndex, int selectedOption, string message, Action toggle) {
		return new ButtonAction() {
			message = message,
			action = () => {
				toggle();
				EmitMapMenuSignal(optionIndex);
			},
			pressed = optionIndex == selectedOption,
		};
	}

	public void EmitCleanMapPreferencesSignal() {
		List<CheckboxOption> checkboxOptions = new List<CheckboxOption>();
		foreach (CleanMapOptionDefinition option in CleanMapSettings.Options) {
			CleanMapToggle toggle = option.Toggle;
			checkboxOptions.Add(new CheckboxOption() {
				message = Tr(option.Label),
				pressed = CleanMapSettings.Get(toggle),
				action = value => {
					CleanMapSettings.Set(toggle, value);
					mapView?.ApplyCleanMapPreferences();
				},
			});
		}

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Tr("Clean Map Preferences"),
				null,
				new List<ButtonAction>(),
				Advisor.None,
				Mood.None,
				hSize: 400,
				margins: new Margins(top: 100),
				checkboxActions: checkboxOptions
			)
		));
	}

	public void EmitWorldSettingsSignal() {
		WorldCharacteristics settings = EngineStorage.gameData.worldCharacteristics;
		int seed = EngineStorage.gameData.seed;

		List<string> lines = [
			TrFormat("[b]Size:[/b] {0}", FormatWorldSize(settings)),
			TrFormat("[b]Landform:[/b] {0}", FormatValue(settings?.landform)),
			TrFormat("[b]Ocean Coverage:[/b] {0}", FormatOceanCoverage(settings?.oceanCoverage)),
			TrFormat("[b]Climate:[/b] {0}", FormatValue(settings?.climate)),
			TrFormat("[b]Temperature:[/b] {0}", FormatValue(settings?.temperature)),
			TrFormat("[b]Age:[/b] {0}", FormatAge(settings?.age)),
			TrFormat("[b]Seed:[/b] {0}", seed),
		];

		var options = new List<ButtonAction> {
			new ButtonAction() {
				message = Tr("Back"),
				action = () => EmitMapMenuSignal(),
			},
		};

		EmitSignal(SignalName.InteractivePopUp, new ParameterWrapper<InteractablePopUp>(
			new OptionsPopUp(
				controller.id,
				Localization.Tr("World Settings"),
				string.Join("\n", lines),
				options,
				Advisor.None,
				Mood.None,
				hSize: 400,
				margins: new Margins(top: 100)
			)
		));
	}

	private static string FormatValue<T>(T? value) where T : struct, Enum {
		return value.HasValue ? Localization.Tr(value.Value.ToString()) : Localization.Tr("Unknown");
	}

	private static string FormatWorldSize(WorldCharacteristics settings) {
		WorldSize worldSize = settings?.worldSize;
		if (worldSize == null) {
			return Localization.Tr("Unknown");
		}

		GameMap map = EngineStorage.gameData.map;
		if (map != null && (worldSize.width != map.numTilesWide || worldSize.height != map.numTilesTall)) {
			return Localization.Tr("Custom");
		}

		return string.IsNullOrEmpty(worldSize.name) ? Localization.Tr("Unknown") : Localization.Tr(worldSize.name);
	}

	private static string FormatOceanCoverage(WorldCharacteristics.OceanCoverage? coverage) {
		return coverage.HasValue ? $"{(int)coverage.Value}%" : Localization.Tr("Unknown");
	}

	private static string FormatAge(WorldCharacteristics.Age? age) {
		return age switch {
			WorldCharacteristics.Age.Billion_3 => Localization.Tr("3 billion years"),
			WorldCharacteristics.Age.Billion_4 => Localization.Tr("4 billion years"),
			WorldCharacteristics.Age.Billion_5 => Localization.Tr("5 billion years"),
			_ => Localization.Tr("Unknown"),
		};
	}
}
