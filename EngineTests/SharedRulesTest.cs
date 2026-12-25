using System.IO;
using System.Text.RegularExpressions;
using EngineTests.Utils;
using Xunit;

namespace EngineTests;

public class SharedRulesTest {
	// Platform adapters choose how to read files. Simulation code must give
	// the same orders and yields for the same game, regardless of the host.
	[Theory]
	[InlineData("AI")]
	[InlineData("C7GameData")]
	[InlineData("EntryPoints")]
	public void SimulationDoesNotSelectRulesByPlatform(string directory) {
		var root = PathUtils.getBasePath("../C7Engine/" + directory);
		var platform = new Regex(@"\b(?:OperatingSystem\.Is\w+|IsOSPlatform|OS\.HasFeature)\s*\(|^\s*#(?:if|elif)\b.*\b(?:IOS|ANDROID|WINDOWS|MACOS|LINUX)\b");
		foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)) {
			if (directory == "C7GameData" && Path.GetRelativePath(root, file) == Path.Combine("Save", "SaveGame.cs"))
				continue; // Streamed JSON on iOS, desktop JSON otherwise.
			foreach (string line in File.ReadLines(file)) {
				if (line.TrimStart().StartsWith("//")) continue;
				Assert.False(platform.IsMatch(line), $"Platform-dependent simulation in {file}: {line.Trim()}");
			}
		}
	}
}
