using System;
using System.IO;
using System.Linq;
using QueryCiv3;

namespace EngineTests.Utils;

public static class Civ3TestData {
	private static readonly string[] DefaultRequiredFiles = {
		"Conquests/conquests.biq",
		"Conquests/Text/PediaIcons.txt",
	};

	public static bool ShouldSkipCiv3DependentTests() {
		// GitHub Actions sets CI, and Civ3 is not installed there. Local
		// contributors can also run without Civ3 assets or CIV3_HOME configured.
		if (Environment.GetEnvironmentVariable("CI") != null) {
			return true;
		}

		return DefaultRequiredFiles.Any(relativePath => !File.Exists(GetCiv3Path(relativePath)));
	}

	// Whether the Civ3 install is the English edition, which tests that read
	// its text by name need: other editions name everything in their own
	// language.
	public static bool IsEnglishEdition() {
		C7GameData.Codex codex = new(GetCiv3Path("Conquests/Text/Civilopedia.txt"));
		return codex.GetEntry("GCON_Enslavement")?.DisplayName == "Enslavement";
	}

	private static string GetCiv3Path(string relativePath) {
		string normalizedPath = relativePath
			.Replace('\\', Path.DirectorySeparatorChar)
			.Replace('/', Path.DirectorySeparatorChar);

		return Path.Combine(Civ3Location.GetCiv3Path(), normalizedPath);
	}
}
