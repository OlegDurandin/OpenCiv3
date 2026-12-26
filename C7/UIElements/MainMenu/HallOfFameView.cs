using System.Collections.Generic;
using C7Engine;
using Godot;
using static Localization;

// The Hall of Fame of the main menu: the best finished games.
public partial class HallOfFameView : CenterContainer {
	private static readonly Color Ink = new("392610");
	private static readonly int[] Columns = [40, 214, 112, 236, 116, 64];

	public override void _Ready() {
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;
		var background = new TextureRect { Texture = TextureLoader.Load("screens.hall_of_fame.background"), MouseFilter = MouseFilterEnum.Stop };
		AddChild(background);
		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Tr("Hall of Fame").ToUpperInvariant());
		TextureButton close = AdvisorUtils.CreateExitButton(background);
		close.Pressed += Close;

		AddRow(background, 84, 15, ["", Tr("Leader"), Tr("Difficulty"), Tr("Result"), Tr("Date"), Tr("Total score")]);
		List<HallOfFameEntry> entries = new HallOfFame(GamePaths.HallOfFamePath).Read();
		for (int i = 0; i < entries.Count; i++) {
			HallOfFameEntry entry = entries[i];
			// The best game has a frame of its own on the background.
			AddRow(background, i == 0 ? 214 : 216 + i * 27, i == 0 ? 16 : 14, [
				(i + 1).ToString(),
				$"{TrName(entry.Leader ?? "")} ({TrName(entry.Civilization ?? "")})",
				Localization.Tr(entry.Difficulty ?? ""),
				entry.Victory == null ? Tr("Destroyed")
					: TrFormat(entry.Won ? "Victory: {0}" : "Defeat: {0}", Localization.Tr(entry.Victory)),
				entry.Year ?? "",
				entry.Score.ToString(),
			]);
		}
		if (entries.Count == 0) {
			CityArt.Caption(background, Tr("No finished games yet."), new(160, 184), new(704, 42), 18);
		}
	}

	public override void _UnhandledKeyInput(InputEvent @event) {
		if (@event is InputEventKey { Pressed: true, Keycode: Key.Escape }) {
			GetViewport().SetInputAsHandled();
			Close();
		}
	}

	private void Close() => GetParent().QueueFree();

	private static void AddRow(Control parent, int y, int size, string[] cells) {
		int x = 122;
		for (int i = 0; i < cells.Length; i++) {
			Label label = CityArt.Caption(parent, cells[i], new(x, y), new(Columns[i] - 6, 30), size);
			label.HorizontalAlignment = i is 0 or 5 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
			label.AddThemeColorOverride("font_color", Ink);
			x += Columns[i];
		}
	}
}
