using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;

[GlobalClass]
[Tool]
public partial class VictoryStatusView : Control {

	[Export] public TextureRect background;
	[Export] public GridContainer gridHeader;
	[Export] public GridContainer grid;

	private TextureButton _close;
	private ScrollContainer _scroll;
	private HistographPanel _histograph;
	private Button _switch;

	private const float LabelColumnWidth = 185f;
	private const float ValueColumnWidth = 40f;

	private const int GridHeaderColumns = 3;
	private const int GridColumns = 6;

	public VictoryStatusView() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		CreateUI();
		ConfigureGrid();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("screens.standing.victory_status.background");

		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<GameViews>().Hide(); };

		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Tr("VICTORY STATUS"));

		// The histograph is the other half of Civ3's F8 screen.
		_histograph = new HistographPanel { Visible = false };
		background.AddChild(_histograph);
		TextureButton close = AdvisorUtils.CreateExitButton(_histograph);
		close.Pressed += () => { this.GetParent<GameViews>().Hide(); };
		_switch = new Button { Position = new(24, 716), Size = new(230, 42), Text = Tr("Histograph"), FocusMode = FocusModeEnum.None };
		_switch.AddThemeFontSizeOverride("font_size", 16);
		_switch.Pressed += () => {
			_histograph.Visible = !_histograph.Visible;
			_switch.Text = _histograph.Visible ? Tr("Victory conditions") : Tr("Histograph");
		};
		background.AddChild(_switch);
	}

	private void ConfigureGrid() {
		gridHeader.Columns = GridHeaderColumns;
		gridHeader.AddThemeConstantOverride("h_separation", 0); // horizontal gap between columns
		gridHeader.AddThemeConstantOverride("v_separation", 5);

		grid.Columns = GridColumns;
		grid.AddThemeConstantOverride("h_separation", 0); // horizontal gap between columns
		grid.AddThemeConstantOverride("v_separation", 5);

		// With many victory conditions the rows don't fit in the frame:
		// they scroll.
		_scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		_scroll.SetPosition(grid.Position);
		_scroll.Size = grid.Size;
		background.RemoveChild(grid);
		_scroll.AddChild(grid);
		background.AddChild(_scroll);
		background.MoveChild(_scroll, _histograph.GetIndex());
	}

	public void ShowView() {
		Show();
		_scroll.ScrollVertical = 0;

		EngineStorage.ReadGameData(gameData => {
			DrawGrid(gameData);
			_histograph.ReadHistory(gameData);
		});
	}

	private void DrawGrid(GameData gameData) {
		ClearGrid();

		Player player = gameData.GetFirstHumanPlayer();
		// In a coalition game we play for our locked alliance, whose members
		// are no rivals.
		List<Player> rivals = gameData.GetKnownRivals(player).Where(r => !Coalition.SameSide(gameData, player, r)).ToList();
		string us = Coalition.Members(gameData, player).Count > 1 ? player.alliance.name : Localization.TrName(player.civilization.name);

		// Render

		AddTitleRow(Tr("To Win"), us, Tr("Top Rival"));

		if (gameData.gameOver && gameData.civ3VictoryType is int code) {
			var winners = gameData.Winners();
			AddHeaderRow(winners.Contains(player) ? Tr("You Win!") : Tr("Game Over"));
			string result = gameData.Civ3ResultTitle ?? $"SAV #{code}";
			string side = winners.Count > 1 ? gameData.winner.alliance.name
				: winners.Count == 1 ? Localization.TrName(winners[0].civilization.name) : "";
			AddDataRow(result, "", side);
		}

		foreach (IVictory vc in gameData.victories) {
			ProcessVictoryCondition(vc, gameData, player, rivals);
		}
	}

	private void ProcessVictoryCondition(IVictory dv, GameData gameData, Player player, List<Player> rivals) {
		VictoryStatus status = dv.Evaluate(player, gameData);
		List<VictoryStatus> rivalStatuses = rivals.Select(r => dv.Evaluate(r, gameData)).ToList();

		AddHeaderRow(Tr(dv.Header()));

		foreach (string[] output in dv.GenerateStatusRows(status, rivalStatuses)) {
			AddDataRow(output);
		}
	}

	private void ClearGrid() {
		foreach (Node child in gridHeader.GetChildren())
			child.QueueFree();

		foreach (Node child in grid.GetChildren())
			child.QueueFree();
	}

	// TODO: Make more use of Godot UI instead of character-base dynamic hackery

	private const string HeaderPadding = "     ";
	private const string Padding = "      ";

	/// Titles; column headers
	public void AddTitleRow(params string[] values) {
		for (int i = 0; i < GridHeaderColumns; i++) {
			var label = MakeLabel(values[i] + HeaderPadding, ValueColumnWidth, HorizontalAlignment.Right);
			label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			label.AddThemeFontSizeOverride("font_size", 18);
			gridHeader.AddChild(label);
		}
	}

	/// A bold, full-width section header row (e.g. "Domination", "Cultural").
	public void AddHeaderRow(string text) {
		var label = MakeLabel(text, LabelColumnWidth, HorizontalAlignment.Left);
		label.AddThemeFontSizeOverride("font_size", 20);
		grid.AddChild(label);

		for (int i = 1; i < GridColumns; i++) {
			bool isLabelCol = i % 2 == 0;
			grid.AddChild(MakeSpacer(isLabelCol ? LabelColumnWidth : ValueColumnWidth));
		}
	}

	private Label MakeLabel(string text, float width, HorizontalAlignment align) {
		var label = new Label
		{
			Text = text,
			HorizontalAlignment = align,
			CustomMinimumSize = new Vector2(width, 0),
			SizeFlagsHorizontal = SizeFlags.ShrinkBegin // don't stretch beyond min width
		};
		return label;
	}

	private Control MakeSpacer(float width) {
		return new Control { CustomMinimumSize = new Vector2(width, 0) };
	}

	/// A data row: label, value; label, value; label, value
	public void AddDataRow(params string[] values) {
		for (int i = 0; i < GridColumns; i++) {
			string valueText = i < values.Length ? values[i] : "";
			bool isLabelCol = i % 2 == 0;

			var valueNode = new Label
			{
				// Label columns hold fixed English text from the victory conditions.
				Text = isLabelCol ? Localization.Tr(valueText) : valueText + Padding,
				HorizontalAlignment = isLabelCol ? HorizontalAlignment.Left : HorizontalAlignment.Right,
				SizeFlagsHorizontal = SizeFlags.ExpandFill
			};
			if (isLabelCol) {
				valueNode.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			}

			grid.AddChild(valueNode);
		}
	}
}
