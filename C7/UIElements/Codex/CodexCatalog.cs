using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using Godot;
using Resource = C7GameData.Resource;
using static Localization;

public enum CodexSection {
	Civilizations,
	Technologies,
	GreatWonders,
	SmallWonders,
	CityImprovements,
	Governments,
	Units,
	TerrainImprovements,
	Terrain,
	Resources,
	GameConcepts,
}

public record CodexUnlock(CodexSection Section, string Key, string Name, string Tooltip);

public class TechnologyLinks {
	public List<ID> Requires;
	public List<ID> LeadsTo;
	public List<CodexUnlock> Unlocks = new();
	public List<string> Summary = new();
}

// One renderable Codex article: a name, optional icon, stat block, and markdown pages.
public class CodexArticle {
	public CodexSection Section;
	public string Key;
	public ID TechnologyId;
	public Civilization.Trait? Trait;
	public TechnologyLinks Links;
	public string Name;
	public ImageTexture Icon;
	public ImageTexture SmallIcon;
	public string Group;
	public List<string> StatLines = new();
	public string Body;
	public string Description;

	public bool HasStats => StatLines.Count > 0;
	public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
}

public static class CodexCatalog {
	public static readonly CodexSection[] SectionOrder = {
		CodexSection.Civilizations,
		CodexSection.Technologies,
		CodexSection.GreatWonders,
		CodexSection.SmallWonders,
		CodexSection.CityImprovements,
		CodexSection.Governments,
		CodexSection.Units,
		CodexSection.TerrainImprovements,
		CodexSection.Terrain,
		CodexSection.Resources,
		CodexSection.GameConcepts,
	};

	public static string SectionTitle(CodexSection section) {
		return section switch {
			CodexSection.Units => Tr("Units"),
			CodexSection.CityImprovements => Tr("City Improvements"),
			CodexSection.GreatWonders => Tr("Great Wonders"),
			CodexSection.SmallWonders => Tr("Small Wonders"),
			CodexSection.Technologies => Tr("Civilization Advances"),
			CodexSection.Civilizations => Tr("Tribes"),
			CodexSection.Governments => Tr("Governments"),
			CodexSection.Terrain => Tr("Terrain"),
			CodexSection.Resources => Tr("Resources"),
			CodexSection.TerrainImprovements => Tr("Worker Actions"),
			CodexSection.GameConcepts => Tr("Game Concepts"),
			_ => section.ToString(),
		};
	}

	public static ImageTexture SectionIcon(CodexSection section, bool large) {
		string file = section switch {
			CodexSection.Units => large ? "Unitlarge.pcx" : "unitsmall.pcx",
			CodexSection.CityImprovements => large ? "Cityimpslarge.pcx" : "cityimpssmall.pcx",
			CodexSection.GreatWonders => large ? "Wonderslarge.pcx" : "wonderssmall.pcx",
			CodexSection.SmallWonders => large ? "swonderlarge.pcx" : "swondersmall.pcx",
			CodexSection.Technologies => large ? "Techlarge.pcx" : "techsmall.pcx",
			CodexSection.Civilizations => large ? "Races/MenuLarge.pcx" : "Races/MenuSMALL.pcx",
			CodexSection.Governments => large ? "Govtlarge.pcx" : "govtsmall.pcx",
			CodexSection.Terrain => large ? "Terrainlarge.pcx" : "terrainsmall.pcx",
			CodexSection.Resources => large ? "Resourceslarge.pcx" : "Resourcessmall.pcx",
			CodexSection.TerrainImprovements => large ? "WorkerActionsLarge.pcx" : "workeractionssmall.pcx",
			CodexSection.GameConcepts => large ? "concepts large.pcx" : "concepts small.pcx",
			_ => null,
		};
		return file == null ? null : TryLoad(() => TextureLoader.LoadByPath("Art/Civilopedia/Icons/" + file));
	}

	public static List<CodexArticle> Build(GameData gameData, CodexSection section) {
		List<CodexArticle> articles = section switch {
			CodexSection.Units => BuildUnits(gameData),
			CodexSection.CityImprovements => BuildBuildings(gameData, BuildingKind.CityImprovement),
			CodexSection.GreatWonders => BuildBuildings(gameData, BuildingKind.GreatWonder),
			CodexSection.SmallWonders => BuildBuildings(gameData, BuildingKind.SmallWonder),
			CodexSection.Technologies => BuildTechnologies(gameData),
			CodexSection.Civilizations => BuildCivilizations(gameData),
			CodexSection.Governments => BuildGovernments(gameData),
			CodexSection.Terrain => BuildTerrain(gameData),
			CodexSection.Resources => BuildResources(gameData),
			CodexSection.TerrainImprovements => BuildTerraforms(gameData),
			CodexSection.GameConcepts => BuildGameConcepts(gameData),
			_ => new List<CodexArticle>(),
		};

		// Concepts keep their authored order; the other sections are indexes.
		if (section != CodexSection.GameConcepts) {
			articles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
		}
		foreach (CodexArticle article in articles) {
			article.Section = section;
		}
		return articles;
	}

	private enum BuildingKind {
		CityImprovement,
		GreatWonder,
		SmallWonder,
	}

	private static void AddShieldCost(CodexArticle article, GameData data, IProducible item, int baseCost) {
		if (baseCost <= 0) return;
		int cost = baseCost;
		if (TouchUI.Enabled && data.rules?.AcceleratedProduction == true)
			cost = C7Engine.EngineStorage.GetUIController()?.ShieldCost(item) ?? baseCost;
		article.StatLines.Add(TrFormat("Cost: {0} shields", cost));
	}

	private static List<CodexArticle> BuildUnits(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (UnitPrototype unit in gameData.unitPrototypes) {
			if (string.IsNullOrEmpty(unit.name)) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, unit.civilopediaEntry, unit.name);
			article.Icon = TryLoad(() => LoadUnitIcon(unit, large: true));
			article.SmallIcon = LoadIcon(() => LoadUnitIcon(unit, large: false), () => article.Icon);

			if (unit.attack > 0) article.StatLines.Add(TrFormat("Attack: {0}", unit.attack));
			if (unit.defense > 0) article.StatLines.Add(TrFormat("Defense: {0}", unit.defense));
			if (unit.movement > 0) article.StatLines.Add(TrFormat("Movement: {0}", unit.movement));
			if (unit.bombard > 0) article.StatLines.Add(TrFormat("Bombard: {0} (rate {1}, range {2})", unit.bombard, unit.rateOfFire, unit.bombardRange));
			if (unit.capacity > 0) article.StatLines.Add(TrFormat("Capacity: {0}", unit.capacity));
			AddShieldCost(article, gameData, unit, unit.shieldCost);
			if (unit.populationCost > 0) article.StatLines.Add(TrFormat("Population cost: {0}", unit.populationCost));
			if (unit.requiredTech != null) article.StatLines.Add(TrFormat("Requires: {0}", TrName(unit.requiredTech.Name)));
			if (unit.requiredResources.Count > 0) article.StatLines.Add(TrFormat("Resources: {0}", Join(unit.requiredResources.Select(r => TrName(r.Name)))));
			if (unit.upgradesTo.Count > 0) article.StatLines.Add(TrFormat("Upgrades to: {0}", Join(unit.upgradesTo.Select(u => TrName(u.name)))));

			articles.Add(article);
		}
		return articles;
	}

	private static ImageTexture LoadUnitIcon(UnitPrototype unit, bool large) {
		string path = large ? unit.art.pediaArt.large : unit.art.pediaArt.small;
		if (string.IsNullOrEmpty(path)) {
			path = large ? unit.art.pediaArt.small : unit.art.pediaArt.large;
		}
		return string.IsNullOrEmpty(path) ? null : TextureLoader.LoadByPath(path);
	}

	private static List<CodexArticle> BuildBuildings(GameData gameData, BuildingKind kind) {
		List<CodexArticle> articles = new();
		foreach (Building building in gameData.Buildings) {
			if (string.IsNullOrEmpty(building.name) || KindOf(building) != kind) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, building.civilopediaEntry, building.name);
			article.Icon = LoadIcon(
				() => LoadPediaIcon(gameData, building.civilopediaEntry),
				() => TextureLoader.Load("building_icons.large", building, useCache: true));
			article.SmallIcon = LoadIcon(
				() => LoadPediaSmallIcon(gameData, building.civilopediaEntry),
				() => TextureLoader.Load("building_icons.small", building, useCache: true));

			AddShieldCost(article, gameData, building, building.shieldCost);
			if (building.maintenanceCost > 0) article.StatLines.Add(TrFormat("Maintenance: {0} gold/turn", building.maintenanceCost));
			if (building.culturePerTurn > 0) article.StatLines.Add(TrFormat("Culture: +{0} per turn", building.culturePerTurn));
			if (building.contentFacesInCity > 0) article.StatLines.Add(TrFormat("Content citizens: +{0}", building.contentFacesInCity));
			if (building.unhappyFacesInCity > 0) article.StatLines.Add(TrFormat("Unhappy citizens: {0}", building.unhappyFacesInCity));
			if (building.requiredTech != null) article.StatLines.Add(TrFormat("Requires: {0}", TrName(building.requiredTech.Name)));
			if (building.requiredResources.Count > 0) article.StatLines.Add(TrFormat("Resources: {0}", Join(building.requiredResources.Select(r => TrName(r.Name)))));
			if (building.renderedObsoleteBy != null) article.StatLines.Add(TrFormat("Obsolete with: {0}", TrName(building.renderedObsoleteBy.Name)));

			articles.Add(article);
		}
		return articles;
	}

	private static BuildingKind KindOf(Building building) {
		if (building.greatWonderProperties != null) {
			return BuildingKind.GreatWonder;
		}
		return building.isSmallWonder ? BuildingKind.SmallWonder : BuildingKind.CityImprovement;
	}

	private static List<CodexArticle> BuildTechnologies(GameData gameData) {
		List<CodexArticle> articles = new();
		Player player = C7Engine.EngineStorage.GetUIController();
		foreach (Tech tech in gameData.techs) {
			if (string.IsNullOrEmpty(tech.Name)) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, tech.CivilopediaEntry, tech.Name);
			article.Icon = LoadIcon(
				() => LoadPediaIcon(gameData, tech.CivilopediaEntry),
				() => TextureLoader.Load("tech_icons.small", tech, useCache: true));
			article.SmallIcon = LoadIcon(
				() => LoadPediaSmallIcon(gameData, tech.CivilopediaEntry),
				() => TextureLoader.Load("tech_icons.small", tech, useCache: true));

			article.TechnologyId = tech.id;
			TechEffects effects = new(gameData, tech, player?.civilization);
			article.Links = new TechnologyLinks {
				Requires = tech.Prerequisites.Select(t => t.id).ToList(),
				LeadsTo = effects.LeadsTo.Select(t => t.id).ToList(),
			};
			AddTechnologyEffects(article, tech, effects);

			if (tech.Prerequisites.Count > 0) article.StatLines.Add(TrFormat("Prerequisites: {0}", Join(tech.Prerequisites.Select(t => TrName(t.Name)))));
			if (!string.IsNullOrEmpty(tech.EraCivilopediaName)) {
				string era = EraUtils.GetEraIndex(tech.EraCivilopediaName) >= 0
					? EraUtils.GetNiceEraName(tech.EraCivilopediaName)
					: PrettifyKey(tech.EraCivilopediaName, "ERA_");
				article.Links.Summary.Add(TrFormat("Era: {0}", Tr(era)));
			}
			if (tech.RequiredForEraAdvancement) article.Links.Summary.Add(Tr("Required for era advancement"));
			if (player != null && !player.HasTech(tech.id) && tech.Cost > 0) {
				article.Links.Summary.Add(TrPlural("Research remaining — {0} beaker", "Research remaining — {0} beakers",
					gameData.TechCostFor(tech, player)));
			}

			article.StatLines.AddRange(article.Links.Summary);
			articles.Add(article);
		}
		return articles;
	}

	internal static string TechnologySummary(string title, Tech tech, TechEffects effects) {
		var article = new CodexArticle { Links = new TechnologyLinks() };
		article.StatLines.Add(title);
		AddTechnologyEffects(article, tech, effects);
		article.StatLines.AddRange(article.Links.Summary);
		if (tech.Prerequisites.Count > 0)
			article.StatLines.Add(TrFormat("Prerequisites: {0}", Join(tech.Prerequisites.Select(t => TrName(t.Name)))));
		return string.Join("\n", article.StatLines);
	}

	private static void AddTechnologyEffects(CodexArticle article, Tech tech, TechEffects effects) {
		void Group(string format, IEnumerable<CodexUnlock> unlocks) {
			var items = unlocks.ToList();
			article.Links.Unlocks.AddRange(items);
			string text = Join(items.Select(item => item.Tooltip).Distinct());
			if (text.Length > 0) article.StatLines.Add(TrFormat(format, text));
		}

		CodexUnlock Unlock(CodexSection section, string key, string name, IEnumerable<Resource> resources = null) {
			string required = resources == null ? "" : Join(resources.Select(r => TrName(r.Name)));
			string tooltip = required.Length == 0 ? TrName(name) : TrFormat("{0} (requires {1})", TrName(name), required);
			return new(section, key, TrName(name), tooltip);
		}

		Group("Reveals — {0}", effects.Resources.Select(r => Unlock(CodexSection.Resources, r.CivilopediaEntry, r.Name)));
		Group("Units — {0}", effects.Units.Select(u => Unlock(CodexSection.Units, u.civilopediaEntry, u.name, u.requiredResources)));
		Group("Buildings — {0}", effects.Buildings.Where(b => !b.IsGreatWonder() && !b.isSmallWonder)
			.Select(b => Unlock(CodexSection.CityImprovements, b.civilopediaEntry, b.name, b.requiredResources)));
		Group("Wonders — {0}", effects.Buildings.Where(b => b.IsGreatWonder() || b.isSmallWonder)
			.Select(b => Unlock(b.IsGreatWonder() ? CodexSection.GreatWonders : CodexSection.SmallWonders, b.civilopediaEntry, b.name, b.requiredResources)));
		Group("Worker actions — {0}", effects.WorkerActions.Select(t => Unlock(CodexSection.TerrainImprovements, t.CivilopediaEntry, t.Name, t.RequiredResources)));
		Group("Governments — {0}", effects.Governments.Select(g => Unlock(CodexSection.Governments, g.civilopediaEntry, g.name)));

		List<string> lines = article.Links.Summary;
		if (tech.BonusTechToFirstCivThatResearches) lines.Add(Tr("Free tech for the first civ to research it"));
		if (tech.EnablesBridges) lines.Add(Tr("Allows roads to act as bridges"));
		if (tech.DoublesWealthProduction) lines.Add(Tr("Doubles wealth production"));
		if (tech.EnablesConscription) lines.Add(Tr("Allows drafting citizens into the army"));
		if (tech.EnablesTradeOverSea) lines.Add(Tr("Enables trade across seas"));
		if (tech.EnablesTradeOverOcean) lines.Add(Tr("Enables trade across oceans"));
		if (tech.EnablesDiplomats) lines.Add(Tr("Allows establishing embassies"));
		if (tech.EnablesMapTrading) lines.Add(Tr("Allows trading maps"));
		if (tech.EnablesCommunicationTrading) lines.Add(Tr("Allows trading contacts"));
		if (tech.EnablesRightOfPassage) lines.Add(Tr("Allows right of passage agreements"));
		if (tech.EnablesMutualProtection) lines.Add(Tr("Allows mutual protection pacts"));
		if (tech.EnablesMilitaryAlliances) lines.Add(Tr("Allows military alliances"));
		if (tech.EnablesTradeEmbargoes) lines.Add(Tr("Allows trade embargoes"));

		if (effects.ObsoleteBuildings.Count > 0) {
			lines.Add(TrFormat("Makes obsolete — {0}", Join(effects.ObsoleteBuildings.Select(b => TrName(b.name)))));
		}
		if (effects.LeadsTo.Count > 0) {
			article.StatLines.Add(TrFormat("Leads to — {0}", Join(effects.LeadsTo.Select(t => TrName(t.Name)))));
		}
	}

	private static List<CodexArticle> BuildCivilizations(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (Civilization civ in gameData.Civilizations) {
			if (string.IsNullOrEmpty(civ.name) || civ.isBarbarian) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, civ.civilopediaEntry, civ.name);
			article.Icon = LoadIcon(
				() => LoadPediaIcon(gameData, civ.civilopediaEntry),
				() => TextureLoader.Load("leader_heads", civ, useCache: true));
			article.SmallIcon = LoadIcon(
				() => LoadPediaSmallIcon(gameData, civ.civilopediaEntry),
				() => article.Icon);

			if (!string.IsNullOrEmpty(civ.leader)) article.StatLines.Add(TrFormat("Leader: {0}", TrName(civ.leader)));
			if (!string.IsNullOrEmpty(civ.adjective)) article.StatLines.Add(TrFormat("Adjective: {0}", TrAdjective(civ)));
			if (!string.IsNullOrEmpty(civ.noun)) article.StatLines.Add(TrFormat("Noun: {0}", TrNoun(civ)));
			if (civ.traits.Count > 0) article.StatLines.Add(TrFormat("Traits: {0}", Join(civ.traits.Select(t => Tr(t.ToString())))));

			articles.Add(article);
		}
		return articles;
	}

	private static List<CodexArticle> BuildGovernments(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (Government gov in gameData.governments) {
			if (string.IsNullOrEmpty(gov.name)) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, gov.civilopediaEntry, gov.name);
			article.Icon = TryLoad(() => LoadPediaIcon(gameData, gov.civilopediaEntry));
			article.SmallIcon = LoadIcon(() => LoadPediaSmallIcon(gameData, gov.civilopediaEntry), () => article.Icon);

			article.StatLines.Add(TrFormat("Corruption: {0}", Tr(gov.corruptionType.ToString())));
			article.StatLines.Add(TrFormat("Hurry production: {0}", PrettifyHurry(gov.hurryingType)));
			if (gov.draftLimit > 0) article.StatLines.Add(TrFormat("Draft limit: {0}", gov.draftLimit));
			if (gov.militaryPoliceLimit > 0) article.StatLines.Add(TrFormat("Military police limit: {0}", gov.militaryPoliceLimit));
			article.StatLines.Add(TrFormat("Worker rate: {0}", gov.workerRate));
			if (gov.allUnitsFree) {
				article.StatLines.Add(Tr("All units free"));
			} else {
				article.StatLines.Add(TrFormat("Free units (town/city/metropolis): {0}/{1}/{2}", gov.freeUnitsPerTown, gov.freeUnitsPerCity, gov.freeUnitsPerMetropolis));
				if (gov.unitCost > 0) article.StatLines.Add(TrFormat("Unit support cost: {0} gold/turn", gov.unitCost));
			}

			articles.Add(article);
		}
		return articles;
	}

	private static List<CodexArticle> BuildTerrain(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (TerrainType terrain in gameData.terrainTypes) {
			if (string.IsNullOrEmpty(terrain.DisplayName)) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, "TERR_" + terrain.Key, terrain.DisplayName);

			article.StatLines.Add(TrFormat("Food: {0}", terrain.baseFoodProduction));
			article.StatLines.Add(TrFormat("Shields: {0}", terrain.baseShieldProduction));
			article.StatLines.Add(TrFormat("Commerce: {0}", terrain.baseCommerceProduction));
			article.StatLines.Add(TrFormat("Movement cost: {0}", terrain.movementCost));
			if (terrain.defenseBonus.amount != 0) article.StatLines.Add(TrFormat("Defense bonus: +{0:0}%", terrain.defenseBonus.amount * 100));
			if (terrain.impassable) article.StatLines.Add(Tr("Impassable"));
			if (!terrain.allowCities) article.StatLines.Add(Tr("Cities cannot be built"));

			articles.Add(article);
		}
		return articles;
	}

	private static List<CodexArticle> BuildResources(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (Resource resource in gameData.Resources) {
			if (string.IsNullOrEmpty(resource.Name) || resource.Key == "NONE") {
				continue;
			}

			CodexArticle article = NewArticle(gameData, resource.CivilopediaEntry, resource.Name);
			article.Icon = LoadIcon(
				() => LoadPediaIcon(gameData, resource.CivilopediaEntry),
				() => TextureLoader.Load("resources.large", resource, useCache: true));
			article.SmallIcon = LoadIcon(
				() => LoadPediaSmallIcon(gameData, resource.CivilopediaEntry),
				() => TextureLoader.Load("resources.small", resource, useCache: true));
			article.Group = resource.Category switch {
				ResourceCategory.BONUS => "Bonus Resources",
				ResourceCategory.LUXURY => "Luxury Resources",
				ResourceCategory.STRATEGIC => "Strategic Resources",
				_ => null,
			};

			article.StatLines.Add(TrFormat("Category: {0}", PrettifyCategory(resource.Category)));
			if (resource.FoodBonus != 0) article.StatLines.Add(TrFormat("Food bonus: +{0}", resource.FoodBonus));
			if (resource.ShieldsBonus != 0) article.StatLines.Add(TrFormat("Shields bonus: +{0}", resource.ShieldsBonus));
			if (resource.CommerceBonus != 0) article.StatLines.Add(TrFormat("Commerce bonus: +{0}", resource.CommerceBonus));
			Tech prerequisite = gameData.GetTech(resource.Prerequisite);
			if (prerequisite != null) article.StatLines.Add(TrFormat("Requires: {0}", TrName(prerequisite.Name)));

			articles.Add(article);
		}
		return articles;
	}

	private static List<CodexArticle> BuildTerraforms(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (Terraform terraform in gameData.Terraforms) {
			if (string.IsNullOrEmpty(terraform.Name)) {
				continue;
			}

			CodexArticle article = NewArticle(gameData, terraform.CivilopediaEntry, terraform.Name);
			article.Icon = TryLoad(() => LoadPediaIcon(gameData, terraform.CivilopediaEntry));
			article.SmallIcon = LoadIcon(() => LoadPediaSmallIcon(gameData, terraform.CivilopediaEntry), () => article.Icon);

			if (terraform.TurnsToComplete > 0) article.StatLines.Add(TrFormat("Turns to complete: {0}", terraform.TurnsToComplete));
			Tech prerequisite = gameData.GetTech(terraform.RequiredTech);
			if (prerequisite != null) article.StatLines.Add(TrFormat("Requires: {0}", TrName(prerequisite.Name)));
			if (terraform.RequiredResources.Count > 0) article.StatLines.Add(TrFormat("Resources: {0}", Join(terraform.RequiredResources.Select(r => TrName(r.Name)))));
			if (terraform.Improvement != null) article.StatLines.Add(TrFormat("Creates: {0}", Tr(PrettifyKey(terraform.Improvement.key, null))));

			articles.Add(article);
		}
		return articles;
	}

	private static List<CodexArticle> BuildGameConcepts(GameData gameData) {
		List<CodexArticle> articles = new();
		foreach (string key in gameData.Codex?.GameConceptKeys ?? []) {
			CodexEntry entry = gameData.Codex.GetEntry(key);
			if (entry == null) {
				continue;
			}

			CodexArticle article = new() {
				Key = key,
				Name = string.IsNullOrEmpty(entry.DisplayName) ? PrettifyKey(key, "GCON_") : entry.DisplayName,
				Body = entry.Body,
				Description = entry.Description,
			};
			articles.Add(article);
		}
		// Also provide a useful destination when playing without Civilopedia.txt.
		foreach (var trait in Enum.GetValues<Civilization.Trait>()) {
			string name = Tr(trait.ToString());
			var civilizations = gameData.Civilizations.Where(c => !c.isBarbarian && c.traits.Contains(trait))
				.Select(c => TrName(c.name)).ToList();
			if (civilizations.Count == 0) continue;
			var article = new CodexArticle {
				Key = $"GCON_Trait_{trait}",
				Trait = trait,
				Name = name,
				Body = gameData.Codex?.GetTraitText(trait, name),
			};
			article.StatLines.Add(Tr("Tribes") + " — " + Join(civilizations));
			articles.Add(article);
		}
		return articles;
	}

	private static CodexArticle NewArticle(GameData gameData, string key, string name) {
		// Our own translation of the name comes first; the Civilopedia's title
		// is in the language of the Civilization III files.
		string translatedName = TrName(name);
		CodexArticle article = new() {
			Key = key,
			Name = translatedName,
		};

		CodexEntry entry = gameData.Codex?.GetEntry(key);
		if (entry != null) {
			if (!string.IsNullOrEmpty(entry.DisplayName) && translatedName == name) {
				article.Name = entry.DisplayName;
			}
			article.Body = entry.Body;
			article.Description = entry.Description;
		}

		return article;
	}

	private static ImageTexture TryLoad(Func<ImageTexture> loader) {
		try {
			return loader();
		} catch (Exception) {
			// Missing or modded icon art; the Codex renders without an icon.
			return null;
		}
	}

	private static ImageTexture LoadIcon(Func<ImageTexture> primary, Func<ImageTexture> fallback) {
		return TryLoad(primary) ?? TryLoad(fallback);
	}

	// Loads the entry's Civilopedia icon from PediaIcons.txt, which points at
	// the full size icon art instead of the small in-game icons.
	private static ImageTexture LoadPediaIcon(GameData gameData, string civilopediaEntry) {
		PediaIcons pediaIcons = gameData.pediaIcons ?? ResolvePediaIcons(gameData);
		string path = pediaIcons?.GetCivilopediaIconPath(civilopediaEntry)
			?? pediaIcons?.GetTechCivilopediaIconPath(civilopediaEntry);
		return string.IsNullOrEmpty(path) ? null : TextureLoader.LoadByPath(path);
	}

	private static ImageTexture LoadPediaSmallIcon(GameData gameData, string civilopediaEntry) {
		PediaIcons pediaIcons = gameData.pediaIcons ?? ResolvePediaIcons(gameData);
		string path = pediaIcons?.GetCivilopediaSmallIconPath(civilopediaEntry);
		if (path == null && civilopediaEntry != null && civilopediaEntry.StartsWith("TECH_", StringComparison.OrdinalIgnoreCase)) {
			path = pediaIcons?.GetTechIconPath(civilopediaEntry);
		}
		return string.IsNullOrEmpty(path) ? null : TextureLoader.LoadByPath(path);
	}

	private static PediaIcons ResolvePediaIcons(GameData gameData) {
		try {
			Util.setModPath(gameData.scenarioSearchPath ?? "");
			gameData.pediaIcons = new PediaIcons(Util.Civ3MediaPath("Text/PediaIcons.txt"));
		} catch (Exception) {
			gameData.pediaIcons = new PediaIcons(null);
		}
		return gameData.pediaIcons;
	}

	private static string Join(IEnumerable<string> values) {
		return string.Join(", ", values.Where(v => !string.IsNullOrEmpty(v)));
	}

	private static string PrettifyKey(string key, string prefix) {
		if (string.IsNullOrEmpty(key)) {
			return "";
		}
		if (prefix != null && key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
			key = key.Substring(prefix.Length);
		}
		return key.Replace('_', ' ');
	}

	private static string PrettifyHurry(Government.HurryProductionType type) {
		return type switch {
			Government.HurryProductionType.CannotHurry => Tr("Cannot hurry"),
			Government.HurryProductionType.ForcedLabor => Tr("Forced labor"),
			Government.HurryProductionType.PaidLabor => Tr("Paid labor"),
			_ => type.ToString(),
		};
	}

	private static string PrettifyCategory(ResourceCategory category) {
		return category switch {
			ResourceCategory.BONUS => Tr("Bonus"),
			ResourceCategory.LUXURY => Tr("Luxury"),
			ResourceCategory.STRATEGIC => Tr("Strategic"),
			ResourceCategory.NONE => Tr("None"),
			_ => category.ToString(),
		};
	}
}
