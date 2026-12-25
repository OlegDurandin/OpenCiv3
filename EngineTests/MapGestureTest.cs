using C7.Map;
using System.Numerics;
using Xunit;

namespace EngineTests;

public class MapGestureTest {
	[Theory]
	[InlineData(95, 3, 90, 0)]
	[InlineData(90, -6, 90, 0)]
	[InlineData(99, 2, 99, 2)]
	public void RouteReleaseIgnoresLiftJitterButAcceptsFinalMovement(int x, int y, int endX, int endY) {
		var gesture = new MapGesture();
		gesture.Begin(1, new(5, 6), 0, true);
		gesture.Drag(1, new(90, 0), 400);
		Assert.Equal(new Vector2(5, 6), gesture.TapStart);
		Assert.Equal(MapGesture.Command.Preview, gesture.End(1, new(x, y), 500, false));
		Assert.Equal(new Vector2(endX, endY), gesture.RoutePoint);
	}

	[Theory]
	[InlineData(32, 18, 1, true)]
	[InlineData(-32, -21, 1, false)]
	[InlineData(0, 36, 1, true)]
	[InlineData(0, 37, 1, false)]
	[InlineData(0, 10, 0.25f, false)]
	[InlineData(0, 9, 0.25f, true)]
	[InlineData(128, 5, 2, false)]
	public void DragAimHoldsOnlyTheImmediateDiamondEdge(int x, int y, float zoom, bool keep) {
		var halfSize = new Vector2(64, 32) * zoom;
		var aim = MapGesture.RetainRouteAim(new(x, y), halfSize);
		Assert.Equal(keep, aim.HasValue);
		if (aim is { } point)
			Assert.True(System.Math.Abs(point.X) / halfSize.X + System.Math.Abs(point.Y) / halfSize.Y < 1);
	}

	[Fact]
	public void PencilInspectionWaitsForAllMapContactsAndCancelDiscardsReleases() {
		var gesture = new MapGesture();
		Assert.False(gesture.HasContacts);
		gesture.Begin(1, Vector2.Zero, 0);
		gesture.Begin(2, Vector2.One, 10);
		gesture.End(2, Vector2.One, 20, false);
		Assert.True(gesture.HasContacts);
		gesture.End(1, Vector2.Zero, 30, false);
		Assert.False(gesture.HasContacts);
		gesture.Begin(3, Vector2.Zero, 50, true);
		gesture.Drag(3, new(80, 0), 400);
		Assert.True(gesture.IsRouting);
		gesture.Cancel();
		Assert.False(gesture.HasContacts);
		Assert.Equal(MapGesture.Command.None, gesture.End(3, new(80, 0), 450, false));
	}

	[Fact]
	public void OnlyAnActiveRouteScrollsAndTheEdgeControlsSpeed() {
		var gesture = new MapGesture();
		var size = new Vector2(1152, 768);
		gesture.Begin(1, size / 2, 0, true);
		Assert.Equal(Vector2.Zero, gesture.RouteScroll(size, 0.02));
		gesture.Drag(1, new(800, 384), 400);
		Assert.Equal(Vector2.Zero, gesture.RouteScroll(size, 0.02));
		gesture.Drag(1, new(1124, 384), 410);
		var slow = gesture.RouteScroll(size, 0.02);
		Assert.True(slow.X > 0 && slow.Y == 0);
		gesture.Drag(1, new(1152, 384), 420);
		var fast = gesture.RouteScroll(size, 0.02);
		Assert.True(fast.X > slow.X);
		Assert.Equal(fast, gesture.RouteScroll(size, 0.01) * 2);
		gesture.Drag(1, Vector2.Zero, 440);
		var corner = gesture.RouteScroll(size, 0.02);
		Assert.True(corner.X < 0 && corner.Y < 0);
		Assert.Equal(fast.Length(), corner.Length(), 4);
		Assert.Equal(gesture.RouteScroll(size, 0.05), gesture.RouteScroll(size, 1));
		gesture.End(1, Vector2.Zero, 500, false);
		Assert.Equal(Vector2.Zero, gesture.RouteScroll(size, 0.02));
	}

	[Fact]
	public void PinchingOrCancellingImmediatelyStopsRouteScrolling() {
		var gesture = new MapGesture();
		var size = new Vector2(1152, 768);
		gesture.Begin(1, size / 2, 0, true);
		gesture.Drag(1, size, 400);
		Assert.True(gesture.RouteScroll(size, 0.02).Y > 0);
		gesture.Begin(2, size / 2, 450);
		Assert.Equal(Vector2.Zero, gesture.RouteScroll(size, 0.02));
		gesture.Cancel();
		gesture.Begin(3, size / 2, 500, true);
		gesture.Drag(3, size, 950);
		gesture.Cancel();
		Assert.Equal(Vector2.Zero, gesture.RouteScroll(size, 0.02));
	}

	[Fact]
	public void HoldingAUnitThenDraggingOnlyPreviewsAndNeverPans() {
		var gesture = new MapGesture();
		gesture.Begin(1, Vector2.Zero, 100, true);
		Assert.Null(gesture.Drag(1, new(5, 0), 180));
		Assert.Null(gesture.Drag(1, new(50, 0), 410));
		Assert.True(gesture.IsRouting);
		Assert.Null(gesture.Drag(1, new(90, 0), 600));
		Assert.Equal(MapGesture.Command.Preview, gesture.End(1, new(90, 0), 700, false));
		Assert.False(gesture.IsRouting);
	}

	[Fact]
	public void QuickPanOnUnitCannotBecomeRouteAndPinchCancelsRoute() {
		var gesture = new MapGesture();
		gesture.Begin(1, Vector2.Zero, 0, true);
		Assert.NotNull(gesture.Drag(1, new(24, 0), 50));
		Assert.NotNull(gesture.Drag(1, new(50, 0), 550));
		Assert.Equal(MapGesture.Command.None, gesture.End(1, new(50, 0), 600, false));
		gesture.Begin(1, Vector2.Zero, 700, true);
		gesture.Drag(1, new(25, 0), 1100);
		Assert.True(gesture.IsRouting);
		gesture.Begin(2, new(75, 0), 1150);
		Assert.False(gesture.IsRouting);
		Assert.Equal(2f, gesture.Drag(2, new(125, 0), 1200).Value.Scale);
		Assert.Equal(MapGesture.Command.None, gesture.End(2, new(125, 0), 1300, false));
		Assert.Equal(MapGesture.Command.None, gesture.End(1, new(25, 0), 1400, false));
	}

	[Fact]
	public void TapAndHoldAreExclusiveAndCancellationIsSilent() {
		var gesture = new MapGesture();
		gesture.Begin(7, new(5, 6), 100);
		Assert.Null(gesture.Drag(7, new(6, 8)));
		Assert.Equal(MapGesture.Command.Tap, gesture.End(7, new(6, 8), 290, false));
		gesture.Begin(7, Vector2.Zero, 400);
		Assert.Equal(MapGesture.Command.Context, gesture.End(7, Vector2.Zero, 930, false));
		gesture.Begin(7, Vector2.Zero, 1000);
		Assert.Equal(MapGesture.Command.None, gesture.End(7, Vector2.Zero, 1900, true));
		gesture.Begin(7, Vector2.Zero, 2000);
		gesture.Cancel();
		Assert.False(gesture.Owns(7));
		Assert.Equal(MapGesture.Command.None, gesture.End(7, Vector2.Zero, 2600, false));
	}

	[Fact]
	public void SlowDragDoesNotOrderAUnitEvenAfterReturningToTheStart() {
		var gesture = new MapGesture();
		gesture.Begin(1, Vector2.Zero, 100);
		Assert.Null(gesture.Drag(1, new(8, 0)));
		Assert.Equal(new Vector2(-14, 0), gesture.Drag(1, new(14, 0)).Value.Pan);
		gesture.Drag(1, Vector2.Zero);
		Assert.Equal(MapGesture.Command.None, gesture.End(1, Vector2.Zero, 800, false));
	}

	[Fact]
	public void PinchTracksTheMidpointAndConsumesBothReleases() {
		var gesture = new MapGesture();
		gesture.Begin(9, new(20, 20), 0);
		gesture.Begin(4, new(60, 20), 40);
		var motion = gesture.Drag(4, new(100, 20)).Value;
		Assert.Equal(new Vector2(-20, 0), motion.Pan);
		Assert.Equal(new Vector2(60, 20), motion.Anchor);
		Assert.Equal(2f, motion.Scale);
		Assert.Equal(MapGesture.Command.None, gesture.End(4, new(100, 20), 100, false));
		Assert.Equal(new Vector2(0, -5), gesture.Drag(9, new(20, 25)).Value.Pan);
		Assert.Equal(MapGesture.Command.None, gesture.End(9, new(20, 25), 140, false));
	}
}
