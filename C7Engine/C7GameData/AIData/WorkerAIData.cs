using System.Collections.Generic;

namespace C7GameData.AIData {
	public class WorkerAIData : UnitAIData {
		public Terraform workerMove;
		public Tile destination;
		public TilePath pathToDestination;
		// Cleaning up pollution and nothing else (Civ3's Shift-D).
		public bool pollutionOnly;
		public bool relieveShortage;
		internal bool harvestHelper;
		public City farmFor;
		internal City growthFarmFor;
		// Only the next job is issued. Replan the rest when it finishes.
		public bool connectingRoad;
		internal (City Hub, City Town)? supplyLink;
		internal City harvestTarget;
		internal City advanceTarget;
		public List<Tile> irrigationChain;
		public bool IsRoute => connectingRoad || irrigationChain != null;

		public override string ToString() {
			return workerMove.UIAction + " at " + destination;
		}
	}
}
