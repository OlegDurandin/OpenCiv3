using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using QueryCiv3.Sav;

namespace QueryCiv3 {
	public class UnsupportedEditionException() : IOException(Text) {
		public const string Text = "This file was made by the original Civilization III or Play the World. Only Conquests files (SAV and BIQ) can be opened.";
	}

	public class SavData {
		public BiqData Bic;
		public Civ3File Sav;

		private int position;
		private ReadOnlySpan<byte> Remaining => Sav.FileData.AsSpan(position);

		public GAME Game;
		public WRLD Wrld;
		public TILE[] Tile;
		public CONT[] Cont;
		public LEAD[] Lead;
		public AIBS[] Aibs;
		public OUTP[] Outp;
		public VLOC[] Vloc;
		public RADT[] Radt;
		public CITY[] City;
		public PEER Peer;
		public PALV[] Palv;
		public DATE[] Date = new DATE[3];
		public PLGI Plgi;
		public CNSL Cnsl;
		public TUTR Tutr;
		public FAXX Faxx;
		public HIST Hist;
		public UNIT[] Unit;
		public IDLS[] Idls;
		public CLNY[] Clny;

		public int[] CitiesPerContinent;
		// Bit k of element i means that civ k knows tech i.
		public IntBitmap[] KnownTechFlags;
		public int[] GreatWonderCityIDs;
		public bool[] GreatWondersBuilt;
		public int[] BuildingData1;
		public int[] BuildingData2;
		public int[] PrototypeStrategy1;
		public int[] PrototypeStrategy2;
		public int[] TechData;

		public int[] ResourceCounts;

		private int DateIndex = 0;

		// LEAD section logic (blegh!):
		public LEAD_LEAD[][] ReputationRelationship;
		public LEAD_LEAD_Diplomacy[,][] LeadLeadDiplomacy;
		public short[][] LeadBldgCount;
		public short[][] LeadBldgInConstruction;
		public short[][] LeadBldgData;
		public int[][] LeadBldgSmallWonderCity;
		public bool[][] LeadBldgSmallWonderBuilt;
		public short[][] LeadPrtoCount;
		public short[][] LeadPrtoInConstruction;
		public short[][] LeadPrtoData;
		public short[][] LeadSpaceshipParts;
		public LEAD_GOOD_LEAD[,][] LeadGoodLead;
		public bool[][] LeadGoodAvailable;
		public int[][] LeadContTargetCity;
		public int[][] LeadContCityCount;
		public int[][] LeadTechQueue;

		private const int LEAD_COUNT = 32; // should always be 32 in Conquests savs
		private const int LEAD_LEN_1 = 412;
		private const int LEAD_LEN_2 = 2696;
		private const int LEAD_LEN_3 = 108;
		private const int LEAD_LEN_4 = 292;

		public RPLT[] Rplt;
		public RPLE[][] RpltRple;
		// Raw, as the edition's encoding isn't known yet when the file is read.
		public byte[][][] RpltRpleDescription;

		public CTZN[][] CityCtzn;
		public CITY_Building[][] CityBuilding;
		public int[][] CityUnitProductionTurns;

		private int CityIndex = 0;
		private const int VALID_CITY_LENGTH = 136;
		private const int CITY_LEN_1 = 556;
		private const int CITY_LEN_2 = 12;
		private const int CITY_LEN_3 = 140;

		public Turn[] HistTurn;
		public int[][] TurnCiv;
		public int[][] TurnPower;
		public int[][] TurnScore;
		public int[][] TurnCulture;
		public int[][] TurnVP;

		private const int BIQ_SECTION_START = 562;

		public SavData(byte[] savBytes, byte[] biqBytes) {
			Bic = new BiqData(biqBytes);
			Load(savBytes);
		}

		private ReadOnlySpan<byte> Read(int length) {
			if ((uint)length > (uint)Remaining.Length)
				throw new InvalidDataException($"Invalid SAV section length {length} at byte {position}.");
			var bytes = Remaining[..length];
			position += length;
			return bytes;
		}

		private void Copy<T>(ref T data, int length = -1, int offset = 0) where T : unmanaged {
			var destination = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref data, 1));
			if (length == -1) length = destination.Length;
			Read(length).CopyTo(destination.Slice(offset, length));
		}

		private int CheckCount<T>(int count) where T : unmanaged {
			if (count < 0 || count > Remaining.Length / Unsafe.SizeOf<T>())
				throw new InvalidDataException($"Invalid SAV count {count} for {typeof(T).Name} at byte {position}.");
			return count;
		}

		private void CopyArray<T>(ref T[] data, int count) where T : unmanaged {
			data = new T[CheckCount<T>(count)];
			var bytes = MemoryMarshal.AsBytes(data.AsSpan());
			Read(bytes.Length).CopyTo(bytes);
		}

		private bool HasHeader(int offset, int header) =>
			Remaining.Length >= offset + sizeof(int) && BinaryPrimitives.ReadInt32LittleEndian(Remaining[offset..]) == header;

		public void Load(byte[] savBytes) {
			if (savBytes.Length < BIQ_SECTION_START || !savBytes.AsSpan().StartsWith("CIV3"u8))
				throw new InvalidDataException("Missing or incomplete CIV3 save header.");
			// Major version 24 is Conquests. The sections of the older editions
			// have other sizes.
			if (savBytes[6] is 17 or 18)
				throw new UnsupportedEditionException();
			Sav = new Civ3File(savBytes);
			position = BIQ_SECTION_START;
			DateIndex = CityIndex = 0;
			// Saved rules override the default BIQ.
			Bic.Load(Read(Sav.ReadInt32(38)).ToArray());

			while (!Remaining.IsEmpty) {
				int sectionStart = position;
				if (Remaining.Length < 4)
					throw new InvalidDataException($"Incomplete SAV header at byte {position}.");
				switch (BinaryPrimitives.ReadInt32LittleEndian(Remaining)) {
					case 0x454d4147: // GAME
						Copy(ref Game);
						CopyArray(ref CitiesPerContinent, Game.NumberOfContinents);
						CopyArray(ref KnownTechFlags, Bic.Tech.Length);
						CopyArray(ref GreatWonderCityIDs, Bic.Bldg.Length);
						CopyArray(ref GreatWondersBuilt, Bic.Bldg.Length);
						CopyArray(ref BuildingData1, Bic.Bldg.Length);
						CopyArray(ref BuildingData2, Bic.Bldg.Length);
						CopyArray(ref PrototypeStrategy1, Bic.Prto.Length);
						CopyArray(ref PrototypeStrategy2, Bic.Prto.Length);
						CopyArray(ref TechData, Bic.Tech.Length);

						// Instantiate City arrays after getting city count
						// Normally it'd be more straightforward to do this at the city case statement itself, but city sections are unique
						//   in that they can have many "dirty" sections which means the case statement might be encountered multiple times
						City = new CITY[CheckCount<CITY>(Game.NumberOfCities)];
						CityCtzn = new CTZN[Game.NumberOfCities][];
						CityBuilding = new CITY_Building[Game.NumberOfCities][];
						CityUnitProductionTurns = new int[Game.NumberOfCities][];

						break;
					case 0x444c5257: // WRLD
						Copy(ref Wrld);
						break;
					case 0x454c4954: // TILE
						CopyArray(ref Tile, checked(Wrld.Width * Wrld.Height) / 2);
						break;
					case 0x544e4f43: // CONT
						CopyArray(ref Cont, Game.NumberOfContinents);
						CopyArray(ref ResourceCounts, Bic.Good.Length);
						break;
					case 0x4441454c: // LEAD
						Lead = new LEAD[LEAD_COUNT];
						ReputationRelationship = new LEAD_LEAD[LEAD_COUNT][];
						LeadLeadDiplomacy = new LEAD_LEAD_Diplomacy[LEAD_COUNT, LEAD_COUNT][];
						LeadBldgCount = new short[LEAD_COUNT][];
						LeadBldgInConstruction = new short[LEAD_COUNT][];
						LeadBldgData = new short[LEAD_COUNT][];
						LeadBldgSmallWonderCity = new int[LEAD_COUNT][];
						LeadBldgSmallWonderBuilt = new bool[LEAD_COUNT][];
						LeadPrtoCount = new short[LEAD_COUNT][];
						LeadPrtoInConstruction = new short[LEAD_COUNT][];
						LeadPrtoData = new short[LEAD_COUNT][];
						LeadSpaceshipParts = new short[LEAD_COUNT][];
						LeadGoodLead = new LEAD_GOOD_LEAD[LEAD_COUNT, Bic.Good.Length][];
						LeadGoodAvailable = new bool[LEAD_COUNT][];
						LeadContTargetCity = new int[LEAD_COUNT][];
						LeadContCityCount = new int[LEAD_COUNT][];
						LeadTechQueue = new int[LEAD_COUNT][];

						for (int i = 0; i < LEAD_COUNT; i++) {
							Copy(ref Lead[i], LEAD_LEN_1);
							CopyArray(ref ReputationRelationship[i], LEAD_COUNT);
							Copy(ref Lead[i], LEAD_LEN_2, LEAD_LEN_1);

							for (int j = 0; j < LEAD_COUNT; j++) {
								int entries = BinaryPrimitives.ReadInt32LittleEndian(Read(4));
								CopyArray(ref LeadLeadDiplomacy[i, j], entries);
							}

							if (Lead[i].RaceID != -1) { // if an actual leader
								CopyArray(ref LeadBldgCount[i], Bic.Bldg.Length);
								CopyArray(ref LeadBldgInConstruction[i], Bic.Bldg.Length);
								CopyArray(ref LeadBldgData[i], Bic.Bldg.Length);
								CopyArray(ref LeadBldgSmallWonderCity[i], Bic.Bldg.Length);
								CopyArray(ref LeadBldgSmallWonderBuilt[i], Bic.Bldg.Length);
								CopyArray(ref LeadPrtoCount[i], Bic.Prto.Length);
								CopyArray(ref LeadPrtoInConstruction[i], Bic.Prto.Length);
								CopyArray(ref LeadPrtoData[i], Bic.Prto.Length);
								CopyArray(ref LeadSpaceshipParts[i], Bic.Rule[0].NumberOfSpaceshipParts);
								for (int j = 0; j < Bic.Good.Length; j++) {
									CopyArray(ref LeadGoodLead[i, j], LEAD_COUNT);
								}
								CopyArray(ref LeadGoodAvailable[i], Bic.Good.Length);
								// Four parallel arrays precede the city counts.
								// The third holds a CITY.ID per continent (-1 if none).
								Read(checked(Wrld.ContinentCount * 8));
								CopyArray(ref LeadContTargetCity[i], Wrld.ContinentCount);
								Read(checked(Wrld.ContinentCount * 4));
								CopyArray(ref LeadContCityCount[i], Wrld.ContinentCount);
							}

							Copy(ref Lead[i], LEAD_LEN_3, LEAD_LEN_1 + LEAD_LEN_2);
							CopyArray(ref LeadTechQueue[i], Lead[i].ScienceQueueSize);
							Copy(ref Lead[i], LEAD_LEN_4, LEAD_LEN_1 + LEAD_LEN_2 + LEAD_LEN_3);
						}
						break;
					case 0x534c5052: // RPLS
						Read(4);
						int rpltLength = CheckCount<RPLT>(BinaryPrimitives.ReadInt32LittleEndian(Read(4)));
						Rplt = new RPLT[rpltLength];
						RpltRple = new RPLE[rpltLength][];
						RpltRpleDescription = new byte[rpltLength][][];
						for (int i = 0; i < rpltLength; i++) {
							Copy(ref Rplt[i]);
							int events = CheckCount<RPLE>(Rplt[i].EventCount);
							RpltRple[i] = new RPLE[events];
							RpltRpleDescription[i] = new byte[events][];
							for (int j = 0; j < events; j++) {
								Copy(ref RpltRple[i][j]);
								int length = Remaining.IndexOf((byte)0);
								if (length < 0)
									throw new InvalidDataException($"Unterminated SAV replay text at byte {position}.");
								RpltRpleDescription[i][j] = Read(length + 1)[..length].ToArray();
							}
						}
						break;
					case 0x53424941: // AIBS
						CopyArray(ref Aibs, Game.NumberOfAirbases);
						break;
					case 0x5054554f: // OUTP
						CopyArray(ref Outp, Game.NumberOfOutposts);
						break;
					case 0x434f4c56: // VLOC
						CopyArray(ref Vloc, Game.NumberOfVPLocations);
						break;
					case 0x54444152: // RADT
						CopyArray(ref Radt, Game.NumberOfRadarTowers);
						break;
					case 0x59544943: // CITY
									 // A full city is followed by smaller CITY records.
						if (HasHeader(4, VALID_CITY_LENGTH)) {
							Copy(ref City[CityIndex], CITY_LEN_1);
							CopyArray(ref CityCtzn[CityIndex], City[CityIndex].Popd.CitizenCount);
							Copy(ref City[CityIndex], CITY_LEN_2, CITY_LEN_1);
							CopyArray(ref CityBuilding[CityIndex], City[CityIndex].Binf.BuildingCount);
							Copy(ref City[CityIndex], CITY_LEN_3, CITY_LEN_1 + CITY_LEN_2);
							CityUnitProductionTurns[CityIndex] = ReadUnitProductionTurns(CityBuilding[CityIndex].Length);
							CityIndex++;
						} else {
							SkipSection();
						}

						break;
					case 0x52454550: // PEER
						Copy(ref Peer);
						break;
					case 0x564c4150: // PALV
						CopyArray(ref Palv, LEAD_COUNT);
						break;
					case 0x45544144: // DATE
						Copy(ref Date[DateIndex++]);
						break;
					case 0x49474c50: // PLGI
						Copy(ref Plgi);
						break;
					case 0x4c534e43: // CNSL
						Copy(ref Cnsl);
						break;
					case 0x52545554: // TUTR
						Copy(ref Tutr);
						break;
					case 0x58584146: // FAXX
						Copy(ref Faxx);
						break;
					case 0x54534948: // HIST
						Copy(ref Hist);
						HistTurn = new Turn[CheckCount<Turn>(Hist.TurnCount)];
						TurnCiv = new int[Hist.TurnCount][];
						TurnPower = new int[Hist.TurnCount][];
						TurnScore = new int[Hist.TurnCount][];
						TurnCulture = new int[Hist.TurnCount][];
						TurnVP = new int[Hist.TurnCount][];

						// Histogram tracks Power, Score, Culture, and optionally Victory Points if that victory condition is enabled:
						for (int i = 0; i < Hist.TurnCount; i++) {
							Copy(ref HistTurn[i]);
							int CivCount = HistTurn[i].RemainingCivs;
							CopyArray(ref TurnCiv[i], CivCount);
							CopyArray(ref TurnPower[i], CivCount);
							CopyArray(ref TurnScore[i], CivCount);
							CopyArray(ref TurnCulture[i], CivCount);
							if (Game.VictoryLocations) {
								CopyArray(ref TurnVP[i], CivCount);
							}
						}
						break;
					case 0x54494e55: // UNIT
									 // Because most units have IDLS sections, it's easier to keep the array lengths the same and accept
									 // that some indexes of Idls will be unused
						Unit = new UNIT[CheckCount<UNIT>(Game.NumberOfUnits)];
						Idls = new IDLS[Game.NumberOfUnits];

						for (int i = 0; i < Game.NumberOfUnits; i++) {
							Copy(ref Unit[i]);
							if (Unit[i].HasIDLSSection) {
								Copy(ref Idls[i]);
							}
						}

						break;
					case 0x47505443: // CTPG
									 // It's unclear what CTPG does, so for now, give it the invalid CITY treatment
						SkipSection();
						break;
					case 0x594e4c43: // CLNY
						CopyArray(ref Clny, Game.NumberOfColonies);
						break;
					default:
						// Conquests pads these sections. PEER may be the last 32
						// bytes, so never probe for PALV beyond the end of the file.
						if (HasHeader(4, 0x52454550)) Read(4); // PEER
						else if (HasHeader(8, 0x4c534e43)) Read(8); // CNSL
						else if (HasHeader(256, 0x564c4150)) Read(256); // PALV
						else throw new InvalidDataException($"Unknown SAV section at byte {position}.");
						break;
				}
				// For array sections the header belongs to the first element.
				// A count of zero with a header present would read it forever.
				if (position == sectionStart)
					throw new InvalidDataException($"Empty SAV section at byte {position}.");
			}
		}

		// After DATE, Conquests writes CITY(8), then one CITY(4) for
		// the count and one per building in BIQ order (0x4bbef0).
		private int[] ReadUnitProductionTurns(int buildings) {
			const int city = 0x59544943;
			var turns = new int[buildings];
			if (!HasHeader(0, city) || !HasHeader(4, 8)) return turns;
			SkipSection();
			if (!HasHeader(0, city) || !HasHeader(4, 4)) return turns;

			int ReadValue() {
				if (!HasHeader(0, city) || !HasHeader(4, 4))
					throw new InvalidDataException($"Missing CITY counter at byte {position}.");
				return BinaryPrimitives.ReadInt32LittleEndian(Read(12)[8..]);
			}

			int count = ReadValue();
			if (count < 0 || count > buildings)
				throw new InvalidDataException($"Invalid CITY counter count {count} at byte {position - 4}.");
			for (int i = 0; i < count; i++)
				turns[i] = ReadValue();
			return turns;
		}

		private void SkipSection() {
			Read(4); // header
			Read(BinaryPrimitives.ReadInt32LittleEndian(Read(4)));
		}
	}
}
