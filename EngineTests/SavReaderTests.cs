using System;
using System.Buffers.Binary;
using System.IO;
using QueryCiv3;
using Xunit;

namespace EngineTests;

public class SavReaderTests {
	// Empty rules header followed by only the sections under test.
	private static SavData Parse(byte[] sections) {
		byte[] rules = new byte[736];
		"BICQ"u8.CopyTo(rules);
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
