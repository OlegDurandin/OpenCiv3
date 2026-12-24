using Xunit;

namespace EngineTests;

public class ListTapTest {
	[Fact]
	public void TradeChangesOnceOnReleaseAndAHoldCanEditGold() {
		var tap = new ListTap();
		tap.Begin(50, 20, 100);
		tap.Move(52, 23);
		Assert.Equal(ListTap.Command.Tap, tap.End(51, 24, 599, false));
		Assert.Equal(ListTap.Command.None, tap.End(51, 24, 601, false));
		tap.Begin(50, 20, 1000);
		Assert.Equal(ListTap.Command.Hold, tap.End(50, 20, 1500, false));
	}

	[Fact]
	public void SwipesCannotChangeTheOfferEvenAfterReturningToTheSameRow() {
		var tap = new ListTap();
		tap.Begin(10, 10, 0);
		tap.Move(10, 50);
		tap.Move(10, 10);
		Assert.Equal(ListTap.Command.None, tap.End(10, 10, 550, false));
		tap.Begin(10, 10, 600);
		Assert.Equal(ListTap.Command.None, tap.End(19, 10, 650, false));
		tap.Begin(10, 10, 700);
		Assert.Equal(ListTap.Command.None, tap.End(10, 10, 800, true));
	}
}
