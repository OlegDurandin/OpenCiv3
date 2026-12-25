using Xunit;

public class TouchGoldTest {
	[Fact]
	public void FirstDigitReplacesAndExcessIsCorrectable() {
		var entry = new TouchGold(52, 70);
		entry.Digit(7);
		entry.Digit(1);
		Assert.Equal(71, entry.Amount);
		Assert.False(entry.Valid);
		entry.Erase();
		entry.Digit(0);
		Assert.True(entry.Valid);
		Assert.Equal(70, entry.Amount);
	}

	[Fact]
	public void KeypadCannotOverflowOrChooseNegativeGold() {
		var entry = new TouchGold(0, int.MaxValue);
		for (int i = 0; i < 50; i++) entry.Digit(9);
		Assert.False(entry.Valid);
		entry.Choose(entry.Amount + 1);
		Assert.Equal(int.MaxValue, entry.Amount);
		entry.Choose(-1);
		Assert.Equal(0, entry.Amount);
	}
}
