using System;
using System.Runtime.InteropServices;

namespace QueryCiv3.Sav {
	// UnitStateType in Conquests. Values are mutually exclusive orders.
	public enum UnitOrder {
		Idle = 0,
		Fortify = 1,
		Intercept = 15,
		GoTo = 16,
		RoadTo = 17,
		RailroadTo = 18,
		CleanPollution = 24,
		Explore = 26,
	}

	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	public unsafe struct UNIT {
		private fixed byte HeaderText[4];
		public int Length;
		public int ID;
		public int X;
		public int Y;
		public int PreviousX;
		public int PreviousY;
		public int OwnerID;
		public int Nationality;
		public int BarbTribe;
		public int UnitType;
		public int ExperienceLevel;

		// TODO: Fully populate all flags
		private fixed byte Flags[4];
		public bool WonWithoutPromotion { get => Util.GetFlag(Flags[0], 1); }
		public bool AttackedThisTurn { get => Util.GetFlag(Flags[0], 2); }
		public bool GeneratedLeader { get => Util.GetFlag(Flags[0], 5); }
		public bool UsedDefensiveBombard { get => Util.GetFlag(Flags[0], 6); }
		public bool Sentry { get => Util.GetFlag(Flags[0], 7); }
		public bool SentryEnemyOnly { get => Util.GetFlag(Flags[1], 0); }

		public int Damage;
		public int MovementUsed; // In road steps (three per point under the standard rules)

		// The amount of progress the worker has made towards its job.
		//
		// This goes up by 2 each turn for a native worker, and 1 each turn for
		// a foreign worker (configurable via PRTO::WorkerStrength).
		public int WorkerProgressTowardsJob;
		public int WorkerJob; // Index into TFRM, -1 if idle
		private int UnknownBuffer2;
		public int LoadedOnUnitId;

		public UnitOrder Order;
		private fixed byte Flags2[8];
		public bool Fortified => Order == UnitOrder.Fortify;
		public bool IsAutomated { get => Flags2[0] != 0; }

		// A utility for trying to understand the values of the various flags.
		public string DumpFlags() {
			string result = "";
			for (int i = 0; i < 4; ++i) {
				result += Flags[i] + " : ";
			}
			foreach (byte value in BitConverter.GetBytes((int)Order))
				result += value + " : ";
			for (int i = 0; i < 8; ++i) {
				result += Flags2[i] + " : ";
			}
			for (int i = 0; i < 4; ++i) {
				result += Flags3[i] + " : ";
			}
			return result;
		}

		public int UseName;

		private fixed byte Text[60];
		public string Name { get => Util.GetString(ref this, 92, 60); }

		public int GoToX;
		public int GoToY;
		private fixed byte UnknownBuffer3[265];

		// if c3c:
		private fixed byte UnknownBuffer4[44];

		private fixed byte Flags3[4];
		public bool HasIDLSSection { get => Util.GetFlag(Flags3[3], 1); }

		private fixed byte UnknownBuffer5[7];
	}
}
