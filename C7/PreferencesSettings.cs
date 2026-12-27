using System;
using C7Engine;

namespace C7.UIElements;

/// <summary>
/// User preferences, stored outside the save file so they stay stable across
/// games and scenarios. Surfaced by the Preferences scene, reachable from the
/// main menu, the in-game GameMenu, and Ctrl-P.
/// </summary>
public static class PreferencesSettings {
	public const string SectionName = "Preferences";
	public const string PromptForResearch = nameof(PromptForResearch);
	public const bool DefaultPromptForResearch = true;
	public const string ShowGrid = nameof(ShowGrid);
	public const bool DefaultShowGrid = false;
	public const string AutosaveTurns = nameof(AutosaveTurns);
	public const int DefaultAutosaveTurns = 5;
	public const int MinAutosaveTurns = 0;
	public const int MaxAutosaveTurns = 99;
	// Civ3's "Advanced Unit Action Buttons": buttons for the orders that
	// otherwise only have a key, such as Shift-D and Shift-Y. Off by default,
	// as in Civ3.
	public const string AdvancedUnitButtons = nameof(AdvancedUnitButtons);
	public const bool DefaultAdvancedUnitButtons = false;
	public const string DetailedUniqueUnits = nameof(DetailedUniqueUnits);
	public const bool DefaultDetailedUniqueUnits = true;
	private const string BatterySaver = "IPadBatterySaver";
	// The iPad once had a single switch for the moves of all the others.
	private static readonly bool showOthers = !C7Settings.GetBoolOrDefault(SectionName, "IPadFastMoves", false);
	public const string Language = nameof(Language);
	public const string DefaultLanguage = Localization.SystemLanguage;

	/// <summary>A switch of Civ3's Preferences screen.</summary>
	public class Switch(string key, bool byDefault) {
		public bool Value {
			get => C7Settings.GetBoolOrDefault(SectionName, key, byDefault);
			set {
				C7Settings.SetBool(SectionName, key, value);
				C7Settings.SaveSettings();
			}
		}
	}

	// All as Civ3 has them. Without the wait, a turn with nothing left to move ends by itself.
	public static readonly Switch WaitAtEndOfTurn = new(nameof(WaitAtEndOfTurn), true);
	public static readonly Switch WonderStarts = new(nameof(WonderStarts), true);
	public static readonly Switch DisorderWarnings = new(nameof(DisorderWarnings), true);
	public static readonly Switch AnimateBattles = new(nameof(AnimateBattles), true);
	public static readonly Switch AnimateMoves = new(nameof(AnimateMoves), true);
	public static readonly Switch AnimateAutomated = new(nameof(AnimateAutomated), true);
	public static readonly Switch AnimateFriends = new(nameof(AnimateFriends), showOthers);
	public static readonly Switch AnimateEnemies = new(nameof(AnimateEnemies), showOthers);
	public static readonly Switch RepeatUnits = new(nameof(RepeatUnits), false);
	public static readonly Switch TeamDiscs = new(nameof(TeamDiscs), false);
	// The engine follows these.
	public static readonly Switch RenegotiateDeals = new(C7Settings.Orders.RenegotiateDeals, true);
	public static readonly Switch StopAutomationForFriends = new(C7Settings.Orders.StopAutomationForFriends, false);
	public static readonly Switch StopAutomationForEnemies = new(C7Settings.Orders.StopAutomationForEnemies, false);

	public static bool GetBatterySaver() => C7Settings.GetBoolOrDefault(SectionName, BatterySaver, true);

	public static void SetBatterySaver(bool value) {
		C7Settings.SetBool(SectionName, BatterySaver, value);
		C7Settings.SaveSettings();
	}

	public static bool GetPromptForResearch() {
		return C7Settings.GetBoolOrDefault(SectionName, PromptForResearch, DefaultPromptForResearch);
	}

	public static void SetPromptForResearch(bool value) {
		C7Settings.SetBool(SectionName, PromptForResearch, value);
		C7Settings.SaveSettings();
	}

	public static bool GetAdvancedUnitButtons() {
		return C7Settings.GetBoolOrDefault(SectionName, AdvancedUnitButtons, DefaultAdvancedUnitButtons);
	}

	public static void SetAdvancedUnitButtons(bool value) {
		C7Settings.SetBool(SectionName, AdvancedUnitButtons, value);
		C7Settings.SaveSettings();
	}

	public static bool GetDetailedUniqueUnits() {
		return C7Settings.GetBoolOrDefault(SectionName, DetailedUniqueUnits, DefaultDetailedUniqueUnits);
	}

	public static void SetDetailedUniqueUnits(bool value) {
		C7Settings.SetBool(SectionName, DetailedUniqueUnits, value);
		C7Settings.SaveSettings();
	}

	public static bool GetShowGrid() {
		return C7Settings.GetBoolOrDefault(SectionName, ShowGrid, DefaultShowGrid);
	}

	public static void SetShowGrid(bool value) {
		C7Settings.SetBool(SectionName, ShowGrid, value);
		C7Settings.SaveSettings();
	}

	public static int GetAutosaveTurns() {
		return Math.Clamp(
			C7Settings.GetIntOrDefault(SectionName, AutosaveTurns, DefaultAutosaveTurns),
			MinAutosaveTurns, MaxAutosaveTurns);
	}

	public static void SetAutosaveTurns(int value) {
		C7Settings.SetInt(SectionName, AutosaveTurns, Math.Clamp(value, MinAutosaveTurns, MaxAutosaveTurns));
		C7Settings.SaveSettings();
	}

	public static string GetLanguage() {
		return C7Settings.GetSettingsValueOrDefault(SectionName, Language, DefaultLanguage);
	}

	public static void SetLanguage(string value) {
		C7Settings.SetValue(SectionName, Language, value);
		C7Settings.SaveSettings();
	}
}
