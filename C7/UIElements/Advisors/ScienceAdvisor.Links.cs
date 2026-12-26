using C7GameData;
using Godot;
using System.Collections.Generic;

public partial class ScienceAdvisor {
	private Button linksMode;
	private Tech linkTarget;
	private string LinkPrompt => Tr("Tap a technology to see its links. Tap it again to clear.");
	private readonly List<Panel> linkMarks = new();

	private void ClearLinks() {
		if (linkTarget == null) return;
		linkTarget = null;
		foreach (var mark in linkMarks) mark.QueueFree();
		linkMarks.Clear();
		if (linksMode.ButtonPressed) _dialogBoxLabel.Text = LinkPrompt;
	}

	private void TraceLinks(Tech target, HashSet<ID> known) {
		bool clear = target == linkTarget;
		ClearLinks();
		if (clear) return;
		linkTarget = target;

		// Stop at known technologies. Scenarios can contain shared branches,
		// missing entries or cycles, so visit each requirement at most once.
		var requirements = new HashSet<Tech> { target };
		var pending = new Stack<Tech>(target.Prerequisites);
		while (pending.TryPop(out var item)) {
			if (item == null || !requirements.Add(item) || known.Contains(item.id)) continue;
			foreach (var earlier in item.Prerequisites) pending.Push(earlier);
		}

		_dialogBoxLabel.Text = $"★  {Tr("Research target")}\n←  {Tr("Still needed")}\n✓  {Tr("Already researched")}\n→  {Tr("Leads to")}";
		foreach (var box in techBoxes) {
			var tech = box.Technology;
			if (tech == target) Mark(box, "★", new("8a5300"));
			else if (requirements.Contains(tech)) {
				if (known.Contains(tech.id)) Mark(box, "✓", new("116344"));
				else Mark(box, "←", new("1047aa"));
			} else if (tech.Prerequisites.Contains(target)) Mark(box, "→", new("7a318e"));
		}
	}

	private void Mark(TechBox box, string symbol, Color color) {
		var frame = new Panel { MouseFilter = MouseFilterEnum.Ignore };
		var style = new StyleBoxFlat { DrawCenter = false, BorderColor = color };
		style.SetBorderWidthAll(3);
		frame.AddThemeStyleboxOverride("panel", style);
		box.AddChild(frame);
		frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		linkMarks.Add(frame);

		var badge = new Label {
			Text = symbol, Position = new(-5, -5), Size = new(20, 20),
			HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = MouseFilterEnum.Ignore
		};
		badge.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = color });
		badge.AddThemeFontSizeOverride("font_size", 15);
		badge.AddThemeColorOverride("font_color", Colors.White);
		frame.AddChild(badge);
	}
}
