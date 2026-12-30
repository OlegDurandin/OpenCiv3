using System;
using System.IO;
using System.Linq;
using Xunit;
using static TouchFiles;

namespace EngineTests;

public class TouchFilesTest : IDisposable {
	private readonly string root = Directory.CreateTempSubdirectory("picker-").FullName;

	public void Dispose() => Directory.Delete(root, true);

	private string Add(string relative) {
		string path = Path.Combine(root, relative);
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		File.WriteAllText(path, "");
		return path;
	}

	[Fact]
	public void LoadListsAllCampaignsNewestFirstWithoutReadingTheWorld() {
		string older = Add("Auto/first/Resume.json");
		string latest = Add("Auto/second/Resume.json");
		File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-1));
		Add("Auto/first/ipad-pins.txt");
		Add("Auto/Old-Turn 009.json");
		Add("Auto/ruler.SAV");
		Add("Other/March.JSON");
		Add("manual.json");
		Add("manual.json.tmp");

		var list = Saves(root, false);
		Assert.Equal(6, list.Count);
		var auto = list.Where(e => e.Group == Group.Automatic).ToList();
		Assert.Equal(3, auto.Count);
		Assert.Equal(older, auto.Last().Path);
		Assert.Equal(latest, auto.Single(e => e.Matches("SECOND", "Resume")).Path);
		Assert.Equal("ruler", list.Single(e => e.Group == Group.Imported).Name);
		Assert.Equal("manual", Assert.Single(Saves(root, true)).Name);
	}

	[Fact]
	public void CampaignLabelsKeepTheOriginalFileAndSearchPath() {
		string path = Add("Auto/C7-2026-12-28 21-17-00 Caesar of the Romans abcdef12/Caesar of the Romans-Turn 009-3200 BC.json");
		var item = Assert.Single(Saves(root, false));
		Assert.Equal("28.12.2026  21:17:00   ·   Caesar · Romans", item.Folder);
		Assert.Equal("Caesar · Romans · Ход 9 · 3200 BC", TurnTitle(item.Name, "Ход {0}"));
		Assert.Equal("My own title", TurnTitle("My own title", "Ход {0}"));
		Assert.Equal(path, item.Path);
		Assert.True(item.Matches("abcdef12", "Caesar"));
	}

	[Fact]
	public void OnlyScenarioBiqsAppearAndSearchIncludesOriginalAndTranslatedNames() {
		Add("conquests.biq");
		Add("Conquests/2 Rise of Rome.biq");
		Add("Conquests/1 Mesopotamia.BIQ");
		Add("Conquests/Intro1 Ancient Treasures.biq");
		Add("Scenarios/Mod/Map.biq");
		Add("Scenarios/Mod/Art/icon.png");
		Add("My game.biq");

		var list = Scenarios(root);
		Assert.Equal(5, list.Count);
		Assert.Equal(Group.Campaign, list[0].Group);
		Assert.True(list[0].Matches("ПОТАМ", "Месопотамия"));
		Assert.True(list[0].Matches("meso", "Месопотамия"));
		Assert.Equal(2, list.Single(e => e.Matches("Rome", "Рим")).Number);
		Assert.Equal(Group.Intro, list[2].Group);
		Assert.Equal(1, list[2].Number);
		Assert.Equal(Group.Other, list.Single(e => e.Name == "Map").Group);
	}

	[Fact]
	public void SaveNameResolvesExistingFileAndNeverOverwritesAnAutosave() {
		string original = Add("Рим.JSON");
		Add("Auto/Resume.json");
		var files = Saves(root, true);
		Assert.Equal(original, SavePath(root, " рим.json ", files));
		Assert.Equal(Path.Combine(root, "Resume.json"), SavePath(root, "Resume", files));
		Assert.Equal(Path.Combine(root, "New.json"), SavePath(root, "New.JSON", files));
	}

	[Theory]
	[InlineData("")]
	[InlineData(" .json ")]
	[InlineData("..")]
	[InlineData("../escape")]
	[InlineData("Auto/Resume")]
	[InlineData(@"Auto\Resume")]
	[InlineData("bad\0name")]
	[InlineData("a:b")]
	public void InvalidSaveNamesAreRejected(string name) {
		Assert.Null(SavePath(root, name, []));
	}

	[Fact]
	public void EmptyOrMissingDirectoriesAreAllowed() {
		Assert.Empty(Scenarios(root));
		Assert.Empty(Saves(Path.Combine(root, "missing"), false));
	}
}
