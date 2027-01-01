using System.Collections.Generic;
using System.Linq;
using Godot;
using System.Threading.Tasks;
using C7GameData;

public partial class TemporaryPopup : Label {
	private int durationInMillis;
	private Tile initialLocation;
	private MapView mapView;

	// Longer messages break into lines of this width, and stay up for longer.
	private const float MaxWidth = 420;
	private const float CharactersPerSecond = 20;
	private const float MinSeconds = 2, MaxSeconds = 7;

	// Static popup queue, shared among all instances
	private static readonly Dictionary<Tile, Queue<TemporaryPopup>> TempPopupQueue = new();

	public override void _Process(double delta) {
		base._Process(delta);
		if (!this.Visible) return;

		var posInQueue = 0;
		if (TempPopupQueue.TryGetValue(initialLocation, out var queue)) {
			posInQueue = queue.ToList().IndexOf(this);
		}

		var popupMargin = Mathf.Max(50 * mapView.cameraZoom, this.Size.Y + 4);
		Vector2 offset = new(-(this.Size.X / 2), -(32 * mapView.cameraZoom) - this.Size.Y -(posInQueue * popupMargin));
		Vector2 screenLocation = mapView.screenLocationOfTileAbsolute(initialLocation);
		Vector2 position = screenLocation + offset;
		// Keep the whole text on the screen while its square is.
		Vector2 screen = GetViewportRect().Size;
		if (new Rect2(Vector2.Zero, screen).HasPoint(screenLocation)) {
			position = position.Clamp(Vector2.Zero, (screen - this.Size).Max(Vector2.Zero));
		}
		this.SetPosition(position);
	}

	public TemporaryPopup(MapView mapView, Tile initialLocation, string text, float durationInSec) {
		ZIndex = 3;
		Text = text;
		this.durationInMillis = (int)(durationInSec * 1000);
		this.mapView = mapView;
		this.initialLocation = initialLocation;

		AddThemeStyleboxOverride("normal", TemporaryPopupStyleBox());
		AddThemeColorOverride("font_color", Colors.White);
		AddThemeFontSizeOverride("font_size", 12);
	}

	public override void _Ready() {
		float width = GetThemeFont("font").GetMultilineStringSize(Text, fontSize: GetThemeFontSize("font_size")).X;
		if (width > MaxWidth) {
			AutowrapMode = TextServer.AutowrapMode.WordSmart;
			HorizontalAlignment = HorizontalAlignment.Center;
			CustomMinimumSize = new(MaxWidth, 0);
		}
	}

	public static StyleBoxFlat TemporaryPopupStyleBox() {
		StyleBoxFlat styleBox = new();
		styleBox.ContentMarginLeft = 2;
		styleBox.ContentMarginRight = 2;
		styleBox.ContentMarginTop = 1;
		styleBox.ContentMarginBottom = 1;
		styleBox.BgColor = Color.FromHtml("1C1C1C70");
		return styleBox;
	}

	public static StyleBoxFlat InfoStyleBox() {
		StyleBoxFlat styleBox = new();
		styleBox.ContentMarginLeft = 5;
		styleBox.ContentMarginRight = 5;
		styleBox.ContentMarginTop = 2;
		styleBox.ContentMarginBottom = 2;
		styleBox.BorderColor = Colors.Black;
		styleBox.BorderWidthBottom = 1;
		styleBox.BorderWidthTop = 1;
		styleBox.BorderWidthLeft = 1;
		styleBox.BorderWidthRight = 1;
		styleBox.BgColor = Color.FromHtml("F8F8F8");
		return styleBox;
	}

	public static Theme GetToolTipTheme() {
		var customTheme = new Theme();
		customTheme.SetStylebox("panel", "TooltipPanel", InfoStyleBox());
		customTheme.SetColor("font_color", "TooltipLabel", Colors.Black);
		return customTheme;
	}

	public static void Show(MapView mapView, Node parent, string msg, Tile rootPosition) {
		if (parent is Game game) game.Atlas?.Record(C7Engine.EngineStorage.gameData.turn, msg, rootPosition);
		TemporaryPopup popup = new(mapView, rootPosition, msg, Mathf.Clamp(msg.Length / CharactersPerSecond, MinSeconds, MaxSeconds));
		parent.AddChild(popup);

		if (TempPopupQueue.TryGetValue(rootPosition, out Queue<TemporaryPopup> queue)) {
			queue.Enqueue(popup);
		} else {
			var newQueue = new Queue<TemporaryPopup>();
			newQueue.Enqueue(popup);
			TempPopupQueue.TryAdd(rootPosition, newQueue);
		}

		if (TouchUI.Enabled) {
			// A quick exit (or loading a save) can free the map before the
			// notification expires. Keep the timer and queue entry scene-bound.
			var timer = new Timer { OneShot = true };
			popup.AddChild(timer);
			timer.Timeout += popup.QueueFree;
			popup.TreeExiting += () => {
				var pending = TempPopupQueue[rootPosition];
				if (pending.Count == 1) TempPopupQueue.Remove(rootPosition);
				else TempPopupQueue[rootPosition] = new(pending.Where(item => item != popup));
			};
			timer.Start(popup.durationInMillis / 1000.0);
		} else popup.ShowPopup();
	}

	public async void ShowPopup() {
		// Wait until we hit our duration then destroy ourself.
		await Task.Delay(durationInMillis);

		Visible = false;
		if (TempPopupQueue.TryGetValue(initialLocation, out Queue<TemporaryPopup> queue)) {
			queue.TryDequeue(out _);
		}
		QueueFree();
	}
}
