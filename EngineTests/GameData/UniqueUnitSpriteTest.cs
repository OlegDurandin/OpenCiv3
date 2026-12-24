using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

public class UniqueUnitSpriteTest {
	private record Entry(string Sheet, int X, int Y, int Width, int Height, int Size);
	private record Clip(string Folder, int Frames, int AnchorX, int AnchorY, float Lunge, string Shot, float? ShotHeight, float? ShotReach, bool SingleStride);
	private static readonly string Folder = Path.Combine(PathUtils.GameModesDir, "civ3", "unit-sprites");

	[Theory]
	[InlineData("PRTO_Legionary", true)]
	[InlineData("PRTO_Hoplite", true)]
	[InlineData("PRTO_Immortals", true)]
	[InlineData("PRTO_Bowman", false)]
	[InlineData("PRTO_Samurai", true)]
	[InlineData("PRTO_Jaguar_Warrior", true)]
	[InlineData("PRTO_Impi", true)]
	[InlineData("PRTO_Berserk", true)]
	[InlineData("PRTO_Musketeer", false)]
	[InlineData("PRTO_Swiss_Mercenary", true)]
	[InlineData("PRTO_Gallic_Swordsman", true)]
	[InlineData("PRTO_Javelin_Thrower", false)]
	[InlineData("PRTO_Libyan_Mercenary", false)]
	[InlineData("PRTO_Enkidu_Warrior", true)]
	[InlineData("PRTO_Chasquis_Scout", false)]
	[InlineData("PRTO_Cossack", true, true)]
	[InlineData("PRTO_Keshik", false, true)]
	[InlineData("PRTO_Ansar_Warrior", true, true)]
	[InlineData("PRTO_Sipahi", true, true)]
	[InlineData("PRTO_Mounted_Warrior", false, true)]
	[InlineData("PRTO_Conquistador", true, true)]
	[InlineData("PRTO_Rider", true, true)]
	[InlineData("PRTO_War_Chariot", false, true)]
	[InlineData("PRTO_Three_Man_Chariot", true, true)]
	[InlineData("PRTO_War_Elephant", false, true)]
	[InlineData("PRTO_Dromon", true, true)]
	[InlineData("PRTO_Carrack", false, true)]
	[InlineData("PRTO_Man-O-War", false, true)]
	[InlineData("PRTO_Hwacha", false, true)]
	[InlineData("PRTO_Panzer", false, true)]
	[InlineData("PRTO_F-15", true, true)]
	public void AnimatedUnitHasCompleteDirectionalAnimations(string key, bool advances, bool singleStride = false) {
		using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "units.json")));
		var unit = manifest.RootElement.GetProperty(key);
		Assert.True(unit.GetProperty("PixelsPerMapPixel").GetInt32() > 0);
		var clips = unit.GetProperty("Animations").Deserialize<Dictionary<string, Clip>>();
		string[] actions = { "DEFAULT", "RUN", "ATTACK1", "DEFEND", "FORTIFY", "DEATH", "VICTORY" };
		foreach (string action in actions) {
			var clip = clips[action];
			Assert.True(clip.Frames > 1);
			Assert.Equal(singleStride && action == "RUN", clip.SingleStride);
			Assert.InRange(clip.Lunge, 0f, 1f);
			Assert.Equal(advances && action == "ATTACK1", clip.Lunge > 0f);
			string shot = key switch {
				"PRTO_Bowman" or "PRTO_Keshik" or "PRTO_Mounted_Warrior" or
				"PRTO_War_Chariot" or "PRTO_War_Elephant" => "Arrow",
				"PRTO_Javelin_Thrower" or "PRTO_Libyan_Mercenary" => "Javelin",
				"PRTO_Chasquis_Scout" => "Stone",
				_ => null,
			};
			if (singleStride && shot == "Arrow" && action == "ATTACK1") {
				Assert.True(clip.ShotHeight > 0);
				Assert.True(clip.ShotReach >= 0);
			}
			Assert.Equal(action == "ATTACK1" ? shot : null, clip.Shot);
			foreach (TileDirection direction in Enum.GetValues<TileDirection>().Where(d => d != TileDirection.INVALID)) {
				string path = Path.Combine(Folder, clip.Folder, direction + ".webp");
				using var file = File.OpenRead(path);
				byte[] header = new byte[25];
				file.ReadExactly(header);
				// Lossless WebP has two 14-bit dimensions following the VP8L signature.
				Assert.True(header.AsSpan(8, 8).SequenceEqual("WEBPVP8L"u8), path);
				Assert.Equal(0x2f, header[20]);
				Assert.Equal(file.Length - 8, (long)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
				int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(21));
				int width = 1 + (size & 0x3fff);
				int height = 1 + ((size >> 14) & 0x3fff);
				Assert.Equal(0, width % clip.Frames);
				Assert.InRange(clip.AnchorX, 0, width / clip.Frames - 1);
				Assert.InRange(clip.AnchorY, 0, height - 1);
			}
		}
	}

	[Fact]
	public void EachUniqueUnitHasItsOwnRectangleInsideAnAtlas() {
		string mode = Path.Combine(PathUtils.GameModesDir, "civ3");
		using var rules = JsonDocument.Parse(File.ReadAllText(Path.Combine(mode, "ruleset.json")));
		var units = rules.RootElement.GetProperty("unitPrototypes").EnumerateArray()
			.Where(u => u.TryGetProperty("flags", out var flags) && flags.EnumerateArray().Any(f => f.GetString() == "startsGoldenAge"))
			.Select(u => u.GetProperty("civilopediaEntry").GetString());
		var sprites = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(Path.Combine(Folder, "units.json")));
		Assert.Equal(units.OrderBy(id => id), sprites.Keys.OrderBy(id => id));

		foreach (var group in sprites.Values.GroupBy(s => s.Sheet)) {
			using var file = File.OpenRead(Path.Combine(Folder, group.Key));
			byte[] header = new byte[24];
			file.ReadExactly(header);
			Assert.Equal(0x89504E470D0A1A0AUL, BinaryPrimitives.ReadUInt64BigEndian(header));
			int width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16));
			int height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20));
			foreach (var rect in group) {
				Assert.True(rect.Width > 0 && rect.Height > 0 && rect.Size > 0);
				Assert.InRange(rect.X, 0, width - rect.Width);
				Assert.InRange(rect.Y, 0, height - rect.Height);
				Assert.Single(group.Where(other =>
					rect.X < other.X + other.Width && rect.X + rect.Width > other.X &&
					rect.Y < other.Y + other.Height && rect.Y + rect.Height > other.Y));
			}
		}
	}
}
