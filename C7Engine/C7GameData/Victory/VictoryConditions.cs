using C7Engine;

namespace C7GameData;

public class VictoryConditions {
	// TODO: default/preferred victory conditions
	public bool AllowDominationVictory { get; set; }
	public bool AllowSpaceRaceVictory { get; set; }
	public bool AllowDiplomaticVictory { get; set; }
	public bool AllowConquestVictory { get; set; }
	public bool AllowCulturalVictory { get; set; }
	public bool AllowWonderVictory { get; set; }
	public bool CityElimination { get; set; }
	public bool Regicide { get; set; }
	public bool MassRegicide { get; set; }
	// Victory point scoring, a game mode (see VictoryPoints).
	public bool VictoryLocations { get; set; }
	public bool CaptureTheFlag { get; set; }
	public bool ReverseCaptureTheFlag { get; set; }
	// A scenario's locked alliances win together (see Coalition).
	public bool CoalitionVictory { get; set; }
	// Computer players knocked out early come back once (see Respawn).
	public bool RespawnAI { get; set; }
	// Civilizations of one culture group start near each other (see GameSetup).
	public bool CulturallyLinkedStart { get; set; }
	public bool PreserveRandomSeed { get; set; } = true;

	// Every victory is on unless switched off: "By default, all Civ III
	// victory conditions are enabled" (the editor's help on Victory
	// Conditions).
	public static VictoryConditions FromSettings() {
		string allowConquestRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowConquestVictory, "");
		string allowDominationRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDominationVictory, "");
		string allowDiplomaticRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDiplomaticVictory, "");
		string allowSpaceRaceRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowSpaceRaceVictory, "");
		string allowCulturalRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowCulturalVictory, "");
		string allowWonderRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowWonderVictory, "");
		// Game modes rather than victories: off unless switched on.
		string regicideRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.Regicide, "");
		string massRegicideRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.MassRegicide, "");
		string eliminationRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.CityElimination, "");
		string victoryPointsRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.VictoryPointScoring, "");
		string respawnRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.RespawnAIPlayers, "");
		string linkedRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.CulturallyLinkedStart, "");
		string preserveSeedRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.PreserveRandomSeed, "");

		VictoryConditions vc = new() {
			AllowConquestVictory = !bool.TryParse(allowConquestRaw, out bool allowConquest) || allowConquest,
			AllowDominationVictory = !bool.TryParse(allowDominationRaw, out bool allowDomination) || allowDomination,
			AllowDiplomaticVictory = !bool.TryParse(allowDiplomaticRaw, out bool allowDiplomatic) || allowDiplomatic,
			AllowSpaceRaceVictory = !bool.TryParse(allowSpaceRaceRaw, out bool allowSpaceRace) || allowSpaceRace,
			AllowCulturalVictory = !bool.TryParse(allowCulturalRaw, out bool allowCultural) || allowCultural,
			AllowWonderVictory = !bool.TryParse(allowWonderRaw, out bool allowWonder) || allowWonder,
			Regicide = bool.TryParse(regicideRaw, out bool regicide) && regicide,
			MassRegicide = bool.TryParse(massRegicideRaw, out bool massRegicide) && massRegicide,
			CityElimination = bool.TryParse(eliminationRaw, out bool elimination) && elimination,
			VictoryLocations = bool.TryParse(victoryPointsRaw, out bool victoryPoints) && victoryPoints,
			RespawnAI = bool.TryParse(respawnRaw, out bool respawn) && respawn,
			CulturallyLinkedStart = bool.TryParse(linkedRaw, out bool linked) && linked,
			PreserveRandomSeed = !bool.TryParse(preserveSeedRaw, out bool preserveSeed) || preserveSeed,
		};

		return vc;
	}
}
