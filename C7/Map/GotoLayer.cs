using System;
using C7GameData;
using C7Engine.Pathing;
using Godot;
using static C7GameData.MapUnit;

namespace C7.Map;
// The layer responsible for drawing the cursor when the player is selecting a
// move via the "goto" command.
public class GotoLayer : LooseLayer {
	public GotoLayer() {
		// Load the font we'll use for the goto move counter.
		//
		// We skip the cache so that we can change the size without affecting other
		// code using the same font.
		//
		// We use FixedSize so Godot can calculate the width of the text for centering.
		gotoLabelFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf", null, ResourceLoader.CacheMode.Ignore);
		gotoLabelFont.FixedSize = 20;

		whiteFontTheme.DefaultFont = gotoLabelFont;
		whiteFontTheme.SetColor("font_color", "Label", Colors.White);
		whiteFontTheme.SetFontSize("font_size", "Label", 20);

		redFontTheme.DefaultFont = gotoLabelFont;
		redFontTheme.SetColor("font_color", "Label", Colors.Red);
		redFontTheme.SetFontSize("font_size", "Label", 20);
	}

	// The GoTo cursor and label fields.
	private AnimatedSprite2D gotoCursorSprite = null;
	private TextureRect staticCursorRect = null;
	private ImageTexture staticCursor = null;
	private Label gotoLabel = null;
	private MovementRange range;
	private readonly Vector2[] outline = new Vector2[5];
	private readonly Color rangeColor = new("89f7ddbe");
	private readonly Color attackColor = new("ff4939");
	private readonly Color warColor = new("ffbc39");
	Theme whiteFontTheme = new();
	Theme redFontTheme = new();
	FontFile gotoLabelFont = new();

	public void DrawStaticGoToCursor(LooseView looseView, Vector2 position, int moves, bool attackingMove) {
		gotoCursorSprite?.Hide();
		gotoLabel?.Hide();
		staticCursorRect?.Hide();
		if (staticCursor == null) {
			staticCursor = (ImageTexture)TextureLoader.LoadAnimation("animations.cursor", "cursor").GetFrameTexture("cursor", 1);
			TextureRect tr = new() { Texture = staticCursor, MouseFilter = Control.MouseFilterEnum.Ignore };
			staticCursorRect = tr;

			gotoLabel = new() {
				Theme = whiteFontTheme, MouseFilter = Control.MouseFilterEnum.Ignore
			};

			looseView.AddChild(staticCursorRect);
			looseView.AddChild(gotoLabel);
		}

		staticCursorRect.Position = position - new Vector2(staticCursor.GetWidth(), staticCursor.GetHeight()) / 2;

		gotoLabel.Theme = whiteFontTheme;
		gotoLabel.Text = moves > 0 || !attackingMove ? moves.ToString() : " ";
		Vector2 labelSize = gotoLabelFont.GetStringSize(gotoLabel.Text);
		gotoLabel.Position = position - labelSize / 2;

		staticCursorRect.Show();
		gotoLabel.Show();
	}

	public override void onBeginDraw(LooseView looseView, GameData gameData) {
		// Hide the cursor if it has been initialized
		gotoCursorSprite?.Hide();
		staticCursorRect?.Hide();
		gotoLabel?.Hide();

		looseView.mapView.game.animationController.updateAnimations();
		range = TouchUI.Enabled ? looseView.mapView.game.GetTouchRange() : null;
	}

	public override void drawObject(LooseView looseView, GameData gameData, Tile tile, Vector2 tileCenter) {
		if (range == null) return;
		var intent = range.AttackAt(tile);
		bool attack = intent != Intent.Disabled;
		if (!attack && !range.Contains(tile)) return;
		Vector2 inset = MapView.cellSize * 0.9f;
		outline[0] = outline[4] = tileCenter + new Vector2(0, -inset.Y);
		outline[1] = tileCenter + new Vector2(inset.X, 0);
		outline[2] = tileCenter + new Vector2(0, inset.Y);
		outline[3] = tileCenter + new Vector2(-inset.X, 0);
		float scale = 1f / looseView.mapView.cameraZoom;
		if (attack) looseView.DrawPolyline(outline, new Color("381609bd"), 5 * scale);
		Color color = intent == Intent.Fight ? attackColor : intent == Intent.WarDeclaration ? warColor : rangeColor;
		looseView.DrawPolyline(outline, color, (attack ? 3f : 1.5f) * scale);
	}

	// The route persists while a touch player pans. Draw each segment once
	// per frame, and keep the marker anchored to the actual destination.
	public override void onEndDraw(LooseView looseView, GameData gameData) {
		var game = looseView.mapView.game;
		var info = game.gotoInfo;
		if (info?.destinationTile == null || !MapUnit.IsMapUnitValid(game.CurrentlySelectedUnit)) return;

		bool attack = info.intent is Intent.Fight or Intent.WarDeclaration;
		var centers = looseView.tileCenters;
		if (info.moveCost >= 0 && info.path != null && !(attack && info.path.PathLength() == 1)) {
			float width = Math.Max(1f / looseView.mapView.cameraZoom, 1f);
			Tile from = game.CurrentlySelectedUnit.location;
			foreach (Tile to in info.path.path) {
				if (centers.TryGetValue(from, out var a) && centers.TryGetValue(to, out var b)
						&& Math.Abs(a.X - b.X) <= 2 * MapView.cellSize.X && Math.Abs(a.Y - b.Y) <= 2 * MapView.cellSize.Y)
					looseView.DrawLine(a, b, Colors.Red, width);
				from = to;
			}
		}
		// Mark the last step payable this turn along the actual planned route.
		if (TouchUI.Enabled && info.moveCost > 1 && info.firstStop != null && info.firstStop != info.destinationTile
				&& centers.TryGetValue(info.firstStop, out var stop)) {
			float scale = 1f / looseView.mapView.cameraZoom;
			looseView.DrawCircle(stop, 10 * scale, new Color("382a13"));
			looseView.DrawCircle(stop, 8 * scale, new Color("ffe593"));
			looseView.DrawCircle(stop, 4 * scale, new Color("382a13"));
		}
		if (centers.TryGetValue(info.destinationTile, out var target)) {
			bool hideCost = info.moveCost < 0 || (attack && info.path?.PathLength() == 1);
			DrawStaticGoToCursor(looseView, target, hideCost ? 0 : info.moveCost, hideCost);
		}
	}
}
