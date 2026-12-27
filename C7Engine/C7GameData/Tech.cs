using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;

namespace C7GameData {
	// Direct dependencies in the current ruleset. Other requirements such as
	// resources and prerequisite buildings can still limit production.
	public class TechEffects {
		public List<UnitPrototype> Units { get; }
		public List<Building> Buildings { get; }
		public List<Building> ObsoleteBuildings { get; }
		public List<Terraform> WorkerActions { get; }
		public List<Resource> Resources { get; }
		public List<Government> Governments { get; }
		public List<Tech> LeadsTo { get; }

		public TechEffects(GameData data, Tech tech, Civilization civ) {
			Units = data.unitPrototypes.Where(u => u.requiredTech == tech && !u.unproducible
				&& (civ == null || u.producibleBy.Contains(civ))).ToList();
			Buildings = data.Buildings.Where(b => b.requiredTech == tech).ToList();
			ObsoleteBuildings = data.Buildings.Where(b => b.renderedObsoleteBy == tech).ToList();
			WorkerActions = data.Terraforms.Where(t => t.RequiredTech == tech.id).ToList();
			Resources = data.Resources.Where(r => r.Prerequisite == tech.id && r.Key != "NONE").ToList();
			Governments = data.governments.Where(g => g.prerequisiteTech == tech.id).ToList();
			LeadsTo = data.techs.Where(t => t.Prerequisites.Contains(tech)).ToList();
		}
	}

	// The in-game representation of a tech that can be researched.
	public class Tech {
		public ID id;
		public string Name { get; set; }
		public string CivilopediaEntry { get; set; }
		public int Cost;
		public bool RequiredForEraAdvancement;
		public bool BonusTechToFirstCivThatResearches;
		public bool EnablesBridges;
		public bool DoublesWealthProduction;

		// What the tech allows in diplomacy: embassies, trading maps and
		// contacts, and the treaties.
		public bool EnablesDiplomats;
		public bool EnablesMapTrading;
		public bool EnablesCommunicationTrading;
		public bool EnablesRightOfPassage;
		public bool EnablesMutualProtection;
		public bool EnablesMilitaryAlliances;
		public bool EnablesTradeEmbargoes;
		// Lets the civ draft citizens into the army (Nationalism).
		public bool EnablesConscription;
		public bool EnablesIrrigationEverywhere;
		public bool DoublesWorkerRate;
		public bool DisablesDiseases;
		// Selling a building recovers shields too (see BuildingSales).
		public bool EnablesRecycling;
		public bool RevealsWorldMap;
		public bool EnablesPrecisionBombing;
		public bool CannotBeTraded;
		public bool PermitsSacrifice;
		public bool EnablesMobilization;

		// Which waters harbors trade across (see TradeNetwork): the coast
		// always, the sea and the ocean with these.
		public bool EnablesTradeOverSea;
		public bool EnablesTradeOverOcean;

		// The civilopedia name of the era this tech is part of
		// (like ERA_Ancient_Times). This is what art lookups are based on.
		public string EraCivilopediaName { get; set; }
		// BIQ era -1 is a scenario marker, not an early research choice.
		public bool IsHidden => EraCivilopediaName == "Hidden";

		// The path, like "Art\tech chooser\Icons\39-Mapmaking-small.pcx", of
		// the small icon for this tech.
		public string SmallIconPath;

		// The position of this tech within the tech advisor UI.
		public int X;
		public int Y;

		public List<Tech> Prerequisites = new();

		// The repeatable advance that follows the whole tree. It is not in the
		// list of technologies and nobody "knows" it, see Rules.FutureTech.
		public bool IsFutureTech => id == Rules.FutureTechId;

		// The backing save tech, for serialization purposes. This should not be
		// made public - add accessors or fields for what you need.
		public SaveTech DataSource { private get; set; }

		public C7GameData.Save.SaveTech ToSaveTech() {
			return DataSource;
		}

		public void FillInPrereqs(List<SaveTech> saveTechs, List<Tech> techs) {
			SaveTech st = saveTechs.Find(st => st.id == this.id);

			foreach (ID prereq in st.Prerequisites) {
				this.Prerequisites.Add(techs.Find(t => t.id == prereq));
			}
		}
	}
}
