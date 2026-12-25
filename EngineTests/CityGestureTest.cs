using Xunit;

namespace EngineTests;

public class CityGestureTest {
	[Fact]
	public void HoldingAResidentMakesADragDistinctFromSwitchingCities() {
		var gesture = new CityGesture();
		gesture.Begin(0, new(250, 150));
		Assert.True(gesture.HoldResident());
		Assert.Equal(CityGesture.Command.Transfer, gesture.End(new(350, 150)));
		gesture.Begin(0, new(250, 150));
		gesture.Move(new(275, 150));
		Assert.False(gesture.HoldResident());
		Assert.Equal(CityGesture.Command.Previous, gesture.End(new(350, 150)));
		gesture.Begin(0, new(250, 150));
		Assert.True(gesture.HoldResident());
		Assert.Equal(CityGesture.Command.None, gesture.End(new(251, 150)));
		gesture.Begin(0, new(250, 150));
		Assert.True(gesture.HoldResident());
		gesture.Cancel();
		Assert.Equal(CityGesture.Command.None, gesture.End(new(350, 150)));
	}

	[Theory]
	[InlineData(3, -6, "Tap")]
	[InlineData(-90, 15, "Next")]
	[InlineData(120, -40, "Previous")]
	[InlineData(100, 100, "None")]
	[InlineData(45, 0, "None")]
	[InlineData(0, -150, "None")]
	public void ClassifiesRelease(int dx, int dy, string expected) {
		var gesture = new CityGesture();
		gesture.Begin(1, new(250, 150));
		Assert.Equal(expected, gesture.End(new(250 + dx, 150 + dy)).ToString());
		Assert.Equal(CityGesture.Command.None, gesture.End(new(250, 150)));
	}

	[Fact]
	public void BacktrackingAndCancellationNeverAssignResidents() {
		var gesture = new CityGesture();
		gesture.Begin(0, new(300, 180));
		gesture.Move(new(300, 240));
		Assert.Equal(CityGesture.Command.None, gesture.End(new(300, 180)));
		gesture.Begin(0, new(300, 180));
		gesture.Cancel();
		Assert.Equal(CityGesture.Command.None, gesture.End(new(60, 180)));
	}
}
