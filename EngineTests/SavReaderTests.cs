using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using QueryCiv3;
using QueryCiv3.Sav;
using Xunit;

namespace EngineTests;

public class SavReaderTests {
	// Empty rules header followed by only the sections under test.
	private static SavData Parse(byte[] sections, params string[] emptyRules) {
		byte[] rules = new byte[736 + 8 * emptyRules.Length];
		"BICQ"u8.CopyTo(rules);
		for (int i = 0; i < emptyRules.Length; i++)
			System.Text.Encoding.ASCII.GetBytes(emptyRules[i]).CopyTo(rules, 736 + 8 * i);
		byte[] save = new byte[562 + rules.Length + sections.Length];
		"CIV3"u8.CopyTo(save);
		BinaryPrimitives.WriteInt32LittleEndian(save.AsSpan(38), rules.Length);
		rules.CopyTo(save, 562);
		sections.CopyTo(save, 562 + rules.Length);
		return new SavData(save, rules);
	}

	[Fact]
	public void FinalPeerWithFourBytesOfPadding() {
		byte[] end = new byte[4 + 32];
		"PEER"u8.CopyTo(end.AsSpan(4));
		BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(8), 24);
		Assert.Equal(24, Parse(end).Peer.Length);
		Assert.Throws<InvalidDataException>(() => Parse(end[..^1]));
		Assert.Throws<InvalidDataException>(() => Parse(end[..3]));
	}

	[Fact]
	public void ReplayTextStopsAtItsTerminatorWithoutAFixedSizeLimit() {
		byte[] replay = new byte[8 + 17 + 18 + 1100 + 1];
		"RPLS"u8.CopyTo(replay);
		replay[4] = 1;
		"RPLT"u8.CopyTo(replay.AsSpan(8));
		replay[8 + 13] = 1;
		"RPLE"u8.CopyTo(replay.AsSpan(8 + 17));
		replay.AsSpan(8 + 17 + 18, 1100).Fill((byte)'A');
		Assert.Equal(System.Linq.Enumerable.Repeat((byte)'A', 1100), Parse(replay).RpltRpleDescription[0][0]);
		Assert.Throws<InvalidDataException>(() => Parse(replay[..^1]));
	}

	private static byte[] Record(params int[] values) {
		byte[] record = new byte[8 + 4 * values.Length];
		"CITY"u8.CopyTo(record);
		BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), 4 * values.Length);
		for (int i = 0; i < values.Length; i++)
			BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8 + 4 * i), values[i]);
		return record;
	}

	// Two cities with three buildings each, both followed by these records.
	private static SavData ParseCities(params byte[][] records) {
		var game = new GAME { NumberOfCities = 2 };
		byte[] header = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref game, 1)).ToArray();
		"GAME"u8.CopyTo(header);
		byte[] city = new byte[556 + 12 + 3 * 12 + 140];
		"CITY"u8.CopyTo(city);
		BinaryPrimitives.WriteInt32LittleEndian(city.AsSpan(4), 136);
		BinaryPrimitives.WriteInt32LittleEndian(city.AsSpan(556 + 8), 3); // BINF count
		byte[] full = [.. city, .. records.SelectMany(r => r)];
		return Parse([.. header, .. full, .. full], "BLDG", "TECH", "PRTO");
	}

	[Fact]
	public void UnitProductionCountersFollowEachCity() {
		var turns = ParseCities(Record(0, 4), Record(3), Record(0), Record(2), Record(5)).CityUnitProductionTurns;
		Assert.Equal(2, turns.Length);
		Assert.All(turns, t => Assert.Equal([0, 2, 5], t));
	}

	[Fact]
	public void CitiesWithoutUnitProductionCountersStartAtZero() {
		Assert.All(ParseCities().CityUnitProductionTurns, t => Assert.Equal([0, 0, 0], t));
		Assert.All(ParseCities(Record(0, 1)).CityUnitProductionTurns, t => Assert.Equal([0, 0, 0], t));
	}

	[Fact]
	public void DamagedUnitProductionCountersAreRejected() {
		Assert.Throws<InvalidDataException>(() => ParseCities(Record(0, 4), Record(3), Record(0), Record(2)));
		Assert.Throws<InvalidDataException>(() => ParseCities(Record(0, 4), Record(4), Record(0), Record(0), Record(0), Record(0)));
		Assert.Throws<InvalidDataException>(() => ParseCities(Record(0, 4), Record(-1)));
	}

	[Theory]
	[InlineData("UNIT")]
	[InlineData("TILE")]
	[InlineData("CLNY")]
	public void PresentSectionWithZeroDeclaredRecordsIsRejected(string name) {
		Assert.Throws<InvalidDataException>(() => Parse(System.Text.Encoding.ASCII.GetBytes(name)));
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(int.MaxValue)]
	public void InvalidReplayCountIsRejectedBeforeAllocation(int count) {
		byte[] replay = new byte[8];
		"RPLS"u8.CopyTo(replay);
		BinaryPrimitives.WriteInt32LittleEndian(replay.AsSpan(4), count);
		Assert.Throws<InvalidDataException>(() => Parse(replay));
	}
}
