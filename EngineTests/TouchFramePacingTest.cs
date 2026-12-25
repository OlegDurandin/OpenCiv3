using System.Collections.Generic;
using Xunit;

public class TouchFramePacingTest {
	[Theory]
	[InlineData(0)]
	[InlineData(60)]
	[InlineData(120)]
	public void QuietFramesReduceTheCapUntilInputOrAnOrder(int normal) {
		var limits = new List<int>();
		var pacing = new TouchFramePacing(normal, limits.Add);
		pacing.Update(2, false);
		pacing.Update(1, true);
		pacing.Update(2, false);
		Assert.Empty(limits);
		pacing.Update(1, false);
		pacing.Update(10, false);
		Assert.Equal(30, Assert.Single(limits));
		pacing.Wake();
		pacing.Wake();
		pacing.Update(3, false);
		pacing.Update(.01, true);
		Assert.Equal(new[] { 30, normal, 30, normal }, limits);
	}

	[Fact]
	public void DoesNotRaiseAnExistingLowLimit() {
		var pacing = new TouchFramePacing(24, _ => Assert.Fail("Unexpected limit change"));
		pacing.Update(5, false);
		pacing.Wake();
	}

	[Theory]
	[InlineData(0)]
	[InlineData(60)]
	[InlineData(120)]
	public void BatterySaverWakesForInputAndBusyFramesAndRestoresOnExit(int normal) {
		var limits = new List<int>();
		var pacing = new TouchFramePacing(normal, limits.Add);
		pacing.SetBatterySaver(true);
		pacing.Update(2, false);
		pacing.Update(5, true);
		pacing.Update(2, false);
		Assert.Equal(30, Assert.Single(limits));
		pacing.Update(1, false);
		pacing.Update(5, false);
		pacing.Wake();
		pacing.Update(3, false);
		pacing.Update(.01, true);
		pacing.Restore();
		Assert.Equal(new[] { 30, 15, 30, 15, 30, normal }, limits);
	}

	[Fact]
	public void SwitchingModesWhileIdleResetsTheQuietTimer() {
		var limits = new List<int>();
		var pacing = new TouchFramePacing(60, limits.Add);
		pacing.Update(4, false);
		pacing.SetBatterySaver(true);
		pacing.Update(3, false);
		pacing.SetBatterySaver(false);
		pacing.Update(2, false);
		Assert.Equal(new[] { 30, 15, 60 }, limits);
		pacing.Update(1, false);
		pacing.Restore();
		Assert.Equal(new[] { 30, 15, 60, 30, 60 }, limits);
	}

	[Fact]
	public void BatterySaverPreservesLowerProjectLimits() {
		var limits = new List<int>();
		var pacing = new TouchFramePacing(24, limits.Add);
		pacing.SetBatterySaver(true);
		pacing.Update(4, false);
		pacing.Restore();
		Assert.Equal(new[] { 15, 24 }, limits);

		var slow = new TouchFramePacing(12, _ => Assert.Fail("Unexpected limit change"));
		slow.SetBatterySaver(true);
		slow.Update(4, false);
		slow.Wake();
		slow.Restore();
	}
}
