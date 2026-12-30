using System.Collections.Generic;

namespace C7GameData.Save {
	// A class representing a single technology that can be researched.
	//
	// This is intended for use in save games, so it does not have recursive
	// references for prereqs.
	public class SaveTech {
		public enum Flag {
			BonusTechToFirstCivThatResearches,
			EnablesBridges,
			DoublesWealthProduction,
			EnablesDiplomats,
			EnablesMapTrading,
			EnablesCommunicationTrading,
			EnablesRightOfPassage,
			EnablesMutualProtection,
			EnablesMilitaryAlliances,
			EnablesTradeEmbargoes,
			EnablesTradeOverSea,
			EnablesTradeOverOcean,
			EnablesConscription,
			EnablesIrrigationEverywhere,
			DoublesWorkerRate,
			RevealsWorldMap,
			EnablesPrecisionBombing,
			CannotBeTraded,
			PermitsSacrifice,
			EnablesMobilization,
			// Ends disease on terrain that sanitation cures (flood plains).
			DisablesDiseases,
			// Selling a building also recovers some of its shields (Recycling).
			EnablesRecycling,
		}

		public ID id;
		public string Name { get; set; }
		public string CivilopediaEntry { get; set; }
		public int Cost;
		public int Flavors;
		public bool RequiredForEraAdvancement;

		// The civilopedia name of the era this tech is part of
		// (like ERA_Ancient_Times). This is what art lookups are based on.
		public string EraCivilopediaName { get; set; }

		// The path, like "Art\tech chooser\Icons\39-Mapmaking-small.pcx", of
		// the small icon for this tech.
		public string SmallIconPath;

		// The position of this tech within the tech advisor UI.
		public int X;
		public int Y;

		public List<ID> Prerequisites = new();

		// Assorted boolean flags for the tech. They're stored in this set
		// rather than as booleans to avoid bloating the json file.
		public HashSet<Flag> flags = new();

		public C7GameData.Tech ToTechWithoutPrereqs() {
			C7GameData.Tech result = new() {
				id = this.id,
				Name = this.Name,
				CivilopediaEntry = this.CivilopediaEntry,
				Cost = this.Cost,
				RequiredForEraAdvancement = this.RequiredForEraAdvancement,
				BonusTechToFirstCivThatResearches = this.flags.Contains(Flag.BonusTechToFirstCivThatResearches),
				EnablesBridges = this.flags.Contains(Flag.EnablesBridges),
				DoublesWealthProduction = this.flags.Contains(Flag.DoublesWealthProduction),
				EnablesDiplomats = this.flags.Contains(Flag.EnablesDiplomats),
				EnablesMapTrading = this.flags.Contains(Flag.EnablesMapTrading),
				EnablesCommunicationTrading = this.flags.Contains(Flag.EnablesCommunicationTrading),
				EnablesRightOfPassage = this.flags.Contains(Flag.EnablesRightOfPassage),
				EnablesMutualProtection = this.flags.Contains(Flag.EnablesMutualProtection),
				EnablesMilitaryAlliances = this.flags.Contains(Flag.EnablesMilitaryAlliances),
				EnablesTradeEmbargoes = this.flags.Contains(Flag.EnablesTradeEmbargoes),
				EnablesTradeOverSea = this.flags.Contains(Flag.EnablesTradeOverSea),
				EnablesTradeOverOcean = this.flags.Contains(Flag.EnablesTradeOverOcean),
				EnablesConscription = this.flags.Contains(Flag.EnablesConscription),
				EnablesIrrigationEverywhere = this.flags.Contains(Flag.EnablesIrrigationEverywhere),
				DoublesWorkerRate = this.flags.Contains(Flag.DoublesWorkerRate),
				DisablesDiseases = this.flags.Contains(Flag.DisablesDiseases),
				EnablesRecycling = this.flags.Contains(Flag.EnablesRecycling),
				RevealsWorldMap = this.flags.Contains(Flag.RevealsWorldMap),
				EnablesPrecisionBombing = this.flags.Contains(Flag.EnablesPrecisionBombing),
				CannotBeTraded = this.flags.Contains(Flag.CannotBeTraded),
				PermitsSacrifice = this.flags.Contains(Flag.PermitsSacrifice),
				EnablesMobilization = flags.Contains(Flag.EnablesMobilization),
				EraCivilopediaName = this.EraCivilopediaName,
				SmallIconPath = this.SmallIconPath,
				X = this.X,
				Y = this.Y,
				DataSource = this,
			};
			return result;
		}
	}

}
