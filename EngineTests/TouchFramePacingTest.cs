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
}
