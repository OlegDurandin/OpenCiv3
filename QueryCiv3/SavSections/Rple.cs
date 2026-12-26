using System;
using System.Runtime.InteropServices;

namespace QueryCiv3.Sav {
	[StructLayout(LayoutKind.Sequential, Pack = 1)]
	public unsafe struct RPLE {
		private fixed byte HeaderText[4];
		public int DataHeader;
		// 1 a city is founded, 4 captured, 5 a wonder is built, 6 a square
		// changes hands, 13 a great leader appears, 14 a golden age begins.
		// Worked out from two saves, where replaying the squares gives exactly
		// the borders of the saved map.
		public byte EventType;
		public byte Player; // LEAD slot
		public short XLocation;
		public short YLocation;
		private fixed byte UnknownBuffer2[4];

		// RPLE ends in a null-terminated string, which is variable length, so it can't be included here
	}
}
