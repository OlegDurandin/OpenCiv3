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
	public bool VictoryLocations { get; set; }
	public bool CaptureTheFlag { get; set; }
	public bool ReverseCaptureTheFlag { get; set; }

	public static VictoryConditions FromSettings() {
		string allowConquestRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowConquestVictory, "");
		string allowDominationRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDominationVictory, "");
		// On unless switched off, as in Civ3.
		string allowDiplomaticRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowDiplomaticVictory, "");
		string allowSpaceRaceRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowSpaceRaceVictory, "");
		string allowCulturalRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowCulturalVictory, "");
		// Off unless switched on: it ends the game when the wonders run out.
		string allowWonderRaw = C7Settings.GetSettingsValueOrDefault(C7Settings.Rules.SectionName, C7Settings.Rules.AllowWonderVictory, "");

		VictoryConditions vc = new() {
			AllowConquestVictory = bool.TryParse(allowConquestRaw, out bool allowConquest) && allowConquest,
			AllowDominationVictory = bool.TryParse(allowDominationRaw, out bool allowDomination) && allowDomination,
			AllowDiplomaticVictory = !bool.TryParse(allowDiplomaticRaw, out bool allowDiplomatic) || allowDiplomatic,
			AllowSpaceRaceVictory = !bool.TryParse(allowSpaceRaceRaw, out bool allowSpaceRace) || allowSpaceRace,
			AllowCulturalVictory = !bool.TryParse(allowCulturalRaw, out bool allowCultural) || allowCultural,
			AllowWonderVictory = bool.TryParse(allowWonderRaw, out bool allowWonder) && allowWonder,
		};

		return vc;
	}
}
