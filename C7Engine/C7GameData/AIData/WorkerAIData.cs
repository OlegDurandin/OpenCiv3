namespace C7GameData.AIData {
	public class WorkerAIData : UnitAIData {
		public Terraform workerMove;
		public Tile destination;
		public TilePath pathToDestination;
		// Cleaning up pollution and nothing else (Civ3's Shift-D).
		public bool pollutionOnly;
		public bool relieveShortage;

		public override string ToString() {
			return workerMove.UIAction + " at " + destination;
		}
	}
}
