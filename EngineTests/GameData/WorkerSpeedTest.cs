using C7GameData;
using Xunit;

namespace EngineTests.GameData;

public class WorkerSpeedTest {
	private static MapUnit MakeWorker(int governmentWorkerRate, bool industrious = false) {
		Civilization civ = new("Testers");
		if (industrious) {
			civ.traits.Add(Civilization.Trait.Industrious);
		}
		Player owner = new() {
			civilization = civ,
			government = new Government() { workerRate = governmentWorkerRate },
		};
		return new MapUnit(ID.None("unit")) {
			owner = owner,
			nationality = civ,
		};
	}

	[Theory]
	[InlineData(1, 1.0f)] // Anarchy: 50%
	[InlineData(2, 2.0f)] // Despotism, Monarchy, Republic...: 100%
	[InlineData(3, 3.0f)] // Democracy: 150%
	[InlineData(4, 4.0f)] // Fascism: 200%
	public void GovernmentWorkerRateScalesWorkerSpeed(int workerRate, float expectedSpeed) {
		Assert.Equal(expectedSpeed, MakeWorker(workerRate).workerSpeed());
	}

	[Fact]
	public void MissingWorkerRateMeansNormalSpeed() {
		Assert.Equal(2.0f, MakeWorker(0).workerSpeed());
	}

	[Fact]
	public void IndustriousBonusStacksWithGovernment() {
		Assert.Equal(4.5f, MakeWorker(3, industrious: true).workerSpeed());
	}
}
