using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Serilog;

namespace C7GameData.Save;

// Brings a C7 save written by an older build up to date with the ruleset of
// its game mode.
//
// A save carries its own copy of the rules (terrain, techs, units, buildings,
// terraforms...), so rules added to the ruleset after the save was written
// never reach it: workers that can't clean pollution, Nationalism without the
// draft, nukes that are ordinary units. When such a save is loaded, each
// definition is matched with the ruleset's one of the same id and name, and
// receives the fields it lacks and the flags and actions it doesn't have yet.
// Values the save already has are kept, except the Lua hooks of terraforms,
// which are code rather than scenario data. Terrain improvements the save
// doesn't have at all (the airfield) are added, since terraforms refer to
// them by key. Games started before new games could allow the space race
// or the cultural and wonder victories get them allowed.
public static class SaveUpgrade {
	private static readonly ILogger log = Log.ForContext(typeof(SaveUpgrade));

	// Saves written from this revision on already have everything the
	// ruleset has. Increase it when the ruleset gains something older saves
	// should pick up.
	public const int CurrentRevision = 22;

	// The revisions that brought the space race, the cultural victory and
	// the wonder victory. New games could not allow them before, so older
	// saves get them switched on, as Civ3 does by default.
	private const int SpaceRaceRevision = 5;
	private const int CulturalVictoryRevision = 6;
	private const int WonderVictoryRevision = 8;

	// Terrain that causes disease, terrain some units cross freely, Fascism's
	// two drawbacks and future technologies.
	private const int DiseaseRevision = 19;

	// What each civilization's AI builds often.
	private const int BuildPreferencesRevision = 20;

	// Terrain without fortresses, shields recovered from buildings sold, and
	// the titles of rulers.
	private const int TitlesRevision = 21;

	// Lists of rule definitions. Civilizations are left out on purpose: their
	// name lists are used up during play.
	private static readonly string[] DefinitionLists = [
		"terrainTypes", "terrainImprovements", "resources", "unitPrototypes",
		"buildings", "experienceLevels", "techs", "citizenTypes", "terraForms",
		"governments", "difficulties", "worldSizes",
	];

	private static readonly string[] TerraformHooks = ["validators", "effects", "aiScore"];

	// Lists whose definitions missing from the save are added.
	private static readonly string[] AddedWhenMissing = ["terrainImprovements"];

	// Fields older saves wrote as 0 before the ruleset gave them a value: a
	// paratrooper's operational range is its airdrop range.
	private static readonly string[] ZeroMeansUnset = ["operationalRange"];

	public static bool IsOutdated(SaveGame save) {
		// Only generated games should inherit standard Conquests rules.
		if (save.GameModeConfig?.baseModeDir != "civ3"
				|| save.GameModeConfig.addonPaths.Any(a => a != "standalone")
				|| save.ScenarioSearchPath != null) return false;
		return save.RulesetRevision < CurrentRevision;
	}

	// Returns the save with the ruleset's missing parts filled in, or the save
	// itself when it's already up to date.
	public static SaveGame FromRuleset(SaveGame save, SaveGame ruleset) {
		if (ruleset is null || !IsOutdated(save)) {
			return save;
		}

		// Leave unrelated definitions alone. Standalone revision 12 still
		// needs the full merge below to restore missing upgrade chains.
		if (save.RulesetRevision == TitlesRevision) {
			var current = save.Clone();
			RestorePlantForest(current, ruleset);
			current.Codex = save.Codex;
			current.pediaIcons = save.pediaIcons;
			current.RulesetRevision = CurrentRevision;
			return current;
		}
		if (save.RulesetRevision is 13 or 14 or 15 || (save.RulesetRevision == 12
				&& !save.GameModeConfig.addonPaths.Contains("standalone"))) {
			SaveGame copy = save.Clone();
			bool changed = RestorePlantForest(copy, ruleset);
			foreach (var tech in copy.Techs) {
				var source = ruleset.Techs.Find(t => t.CivilopediaEntry == tech.CivilopediaEntry && t.id == tech.id);
				if (source == null) continue;
				foreach (var flag in source.flags) {
					if (flag is SaveTech.Flag.EnablesMobilization or SaveTech.Flag.DoublesWealthProduction or SaveTech.Flag.EnablesIrrigationEverywhere or SaveTech.Flag.DoublesWorkerRate
							or SaveTech.Flag.RevealsWorldMap or SaveTech.Flag.EnablesPrecisionBombing)
						changed |= tech.flags.Add(flag);
				}
			}
			var armor = copy.UnitPrototypes.Find(u => u.civilopediaEntry == "PRTO_Modern_Armor");
			if (armor != null && armor.requiredResources.SetEquals(["Oil", "Rubber"])
					&& ruleset.UnitPrototypes.Any(u => u.civilopediaEntry == armor.civilopediaEntry
						&& u.requiredResources.Contains("Aluminum")))
				changed |= armor.requiredResources.Add("Aluminum");
			foreach (var unit in copy.UnitPrototypes) {
				if (ruleset.UnitPrototypes.Any(u => u.civilopediaEntry == unit.civilopediaEntry && u.name == unit.name
						&& u.flags.Contains(SaveUnitPrototype.Flag.Enslave)))
					changed |= unit.flags.Add(SaveUnitPrototype.Flag.Enslave);
			}
			changed |= AddDiseaseRevision(copy, ruleset);
			changed |= AddBuildPreferences(copy, ruleset);
			changed |= AddTitlesRevision(copy, ruleset);
			if (!changed) return save;
			copy.Codex = save.Codex;
			copy.pediaIcons = save.pediaIcons;
			copy.RulesetRevision = CurrentRevision;
			return copy;
		}

		JsonObject saveJson = save.ToJson();
		JsonObject rulesetJson = ruleset.ToJson();
		int changes = 0;

		foreach (string list in DefinitionLists) {
			if (saveJson[list] is not JsonArray saved || rulesetJson[list] is not JsonArray defined) {
				continue;
			}
			string[] overwritten = list == "terraForms" ? TerraformHooks : [];
			foreach (JsonObject definition in defined.OfType<JsonObject>()) {
				if (FindMatch(saved, definition) is JsonObject match) {
					changes += Merge(match, definition, overwritten);
				} else if (AddedWhenMissing.Contains(list)) {
					saved.Add(definition.DeepClone());
					++changes;
				}
			}
		}
		if (saveJson["rules"] is JsonObject rules && rulesetJson["rules"] is JsonObject definedRules) {
			changes += Merge(rules, definedRules, []);
		}
		if (saveJson["victoryConditions"] is JsonObject conditions) {
			if (save.RulesetRevision < SpaceRaceRevision) {
				conditions["allowSpaceRaceVictory"] = true;
				++changes;
			}
			if (save.RulesetRevision < CulturalVictoryRevision) {
				conditions["allowCulturalVictory"] = true;
				++changes;
			}
			if (save.RulesetRevision < WonderVictoryRevision) {
				conditions["allowWonderVictory"] = true;
				++changes;
			}
		}

		SaveGame upgraded = SaveGame.FromJson(saveJson);
		upgraded.Codex = save.Codex;
		upgraded.pediaIcons = save.pediaIcons;
		if (save.RulesetRevision < DiseaseRevision && AddDiseaseRevision(upgraded, ruleset)) ++changes;
		if (save.RulesetRevision < BuildPreferencesRevision && AddBuildPreferences(upgraded, ruleset)) ++changes;
		if (save.RulesetRevision < TitlesRevision && AddTitlesRevision(upgraded, ruleset)) ++changes;
		upgraded.RulesetRevision = CurrentRevision;
		log.Information("Upgraded a save from ruleset revision {From} to {To}: {Changes} rule fields updated",
			save.RulesetRevision, CurrentRevision, changes);
		return upgraded;
	}

	// Standard saves already had the job and its technology, but no worker
	// could perform it and the job had no validation or effect.
	private static bool RestorePlantForest(SaveGame save, SaveGame ruleset) {
		var job = save.TerraForms.Find(t => t.CivilopediaEntry == "TFRM_Plant_Forest");
		var worker = save.UnitPrototypes.Find(u => u.civilopediaEntry == "PRTO_Worker");
		if (job == null || worker == null || job.Validators.Count != 0 || job.Effects.Count != 0) return false;
		var source = ruleset.TerraForms.Find(t => t.Id == job.Id && t.CivilopediaEntry == job.CivilopediaEntry);
		if (source == null || source.Effects.Count == 0 || !ruleset.UnitPrototypes.Any(u =>
				u.civilopediaEntry == worker.civilopediaEntry && u.name == worker.name && u.terraformActions.Contains(source.Id)))
			return false;
		job.Validators.AddRange(source.Validators);
		job.Effects.AddRange(source.Effects);
		worker.terraformActions.Add(job.Id);
		return true;
	}

	// These are plain numbers and switches: an older save reads back as having
	// them set to zero, which the merge takes for the save's own choice.
	private static bool AddDiseaseRevision(SaveGame save, SaveGame ruleset) {
		bool changed = false;
		foreach (var terrain in save.TerrainTypes) {
			var source = ruleset.TerrainTypes.Find(t => t.Key == terrain.Key);
			if (source?.causesDisease != true || terrain.causesDisease) continue;
			terrain.causesDisease = true;
			terrain.diseaseCuredBySanitation = source.diseaseCuredBySanitation;
			terrain.diseaseStrength = source.diseaseStrength;
			changed = true;
		}
		foreach (var tech in save.Techs) {
			if (ruleset.Techs.Any(t => t.id == tech.id && t.CivilopediaEntry == tech.CivilopediaEntry
					&& t.flags.Contains(SaveTech.Flag.DisablesDiseases)))
				changed |= tech.flags.Add(SaveTech.Flag.DisablesDiseases);
		}
		foreach (var unit in save.UnitPrototypes) {
			var source = ruleset.UnitPrototypes.Find(u => u.civilopediaEntry == unit.civilopediaEntry && u.name == unit.name);
			if (source == null || source.ignoredTerrain.IsSubsetOf(unit.ignoredTerrain)) continue;
			unit.ignoredTerrain.UnionWith(source.ignoredTerrain);
			changed = true;
		}
		foreach (var government in save.Governments) {
			var source = ruleset.Governments.Find(g => g.civilopediaEntry == government.civilopediaEntry && g.name == government.name);
			if (source == null || government.xenophobic == source.xenophobic && government.forcedResettlement == source.forcedResettlement) continue;
			government.xenophobic |= source.xenophobic;
			government.forcedResettlement |= source.forcedResettlement;
			changed = true;
		}
		if (save.Rules.FutureTechCost == 0 && ruleset.Rules.FutureTechCost > 0) {
			save.Rules.FutureTechCost = ruleset.Rules.FutureTechCost;
			changed = true;
		}
		return changed;
	}

	private static bool AddBuildPreferences(SaveGame save, SaveGame ruleset) {
		bool changed = false;
		foreach (var civ in save.Civilizations.Where(c => c.buildOften.Count == 0)) {
			var source = ruleset.Civilizations.Find(c => c.civilopediaEntry == civ.civilopediaEntry && c.name == civ.name);
			if (source == null || source.buildOften.Count == 0) continue;
			civ.buildOften.UnionWith(source.buildOften);
			changed = true;
		}
		return changed;
	}

	private static bool AddTitlesRevision(SaveGame save, SaveGame ruleset) {
		bool changed = false;
		foreach (var terrain in save.TerrainTypes.Where(t => t.allowForts)) {
			if (ruleset.TerrainTypes.Find(t => t.Key == terrain.Key)?.allowForts != false) continue;
			terrain.allowForts = false;
			changed = true;
		}
		foreach (var tech in save.Techs) {
			if (ruleset.Techs.Any(t => t.id == tech.id && t.CivilopediaEntry == tech.CivilopediaEntry
					&& t.flags.Contains(SaveTech.Flag.EnablesRecycling)))
				changed |= tech.flags.Add(SaveTech.Flag.EnablesRecycling);
		}
		foreach (var government in save.Governments.Where(g => g.rulerTitles.Count == 0)) {
			var source = ruleset.Governments.Find(g => g.civilopediaEntry == government.civilopediaEntry);
			if (source == null || source.rulerTitles.Count == 0) continue;
			government.rulerTitles.AddRange(source.rulerTitles);
			changed = true;
		}
		foreach (var civ in save.Civilizations.Where(c => c.leaderTitle == null)) {
			var source = ruleset.Civilizations.Find(c => c.civilopediaEntry == civ.civilopediaEntry && c.leader == civ.leader);
			if (source?.leaderTitle == null) continue;
			civ.leaderTitle = source.leaderTitle;
			changed = true;
		}
		return changed;
	}

	private static string Key(JsonObject definition) {
		foreach (string field in new[] { "id", "key", "name" }) {
			if (definition[field] is JsonValue value && value.TryGetValue(out string key)) {
				return key;
			}
		}
		return null;
	}

	private static JsonObject FindMatch(JsonArray saved, JsonObject definition) {
		string key = Key(definition);
		if (key is null) {
			return null;
		}
		string name = definition["name"]?.ToString();
		return saved.OfType<JsonObject>().FirstOrDefault(candidate =>
			Key(candidate) == key && (name is null || candidate["name"]?.ToString() == name));
	}

	// Copies into `saved` what `defined` has and it lacks. Returns the number
	// of fields changed.
	private static int Merge(JsonObject saved, JsonObject defined, string[] overwritten) {
		int changes = 0;
		foreach ((string field, JsonNode value) in defined.ToList()) {
			JsonNode current = saved[field];
			if (overwritten.Contains(field)) {
				if (!JsonNode.DeepEquals(current, value)) {
					saved[field] = value?.DeepClone();
					++changes;
				}
			} else if (!saved.ContainsKey(field) || current is null) {
				saved[field] = value?.DeepClone();
				++changes;
			} else if (ZeroMeansUnset.Contains(field) && current is JsonValue zero && zero.TryGetValue(out int z) && z == 0
				  && value is JsonValue set && set.TryGetValue(out int v) && v != 0) {
				saved[field] = v;
				++changes;
			} else if (current is JsonArray currentList && value is JsonArray definedList
				  && IsStringList(currentList) && IsStringList(definedList)) {
				HashSet<string> have = currentList.Select(v => v.ToString()).ToHashSet();
				foreach (JsonNode item in definedList) {
					if (have.Add(item.ToString())) {
						currentList.Add(item.DeepClone());
						++changes;
					}
				}
			} else if (current is JsonObject currentObject && value is JsonObject definedObject) {
				changes += Merge(currentObject, definedObject, []);
			}
		}
		return changes;
	}

	private static bool IsStringList(JsonArray list) {
		return list.All(item => item is JsonValue value && value.TryGetValue(out string _));
	}
}
