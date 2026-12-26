using C7Engine;
using C7GameData;
using Godot;
using System.Linq;
using static Localization;

public partial class ScienceAdvisor {
	private Button planButton;
	private ColorRect planOverlay;
	internal bool PlanOpen => planOverlay != null;

	internal bool ClosePlan() {
		if (planOverlay == null) return false;
		planOverlay.Hide();
		planOverlay.QueueFree();
		planOverlay = null;
		return true;
	}

	private void OpenPlan() {
		if (planOverlay != null) return;
		EngineStorage.ReadGameData(data => {
			Player player = data.GetFirstHumanPlayer();
			var original = player.ResearchQueue.ToArray();
			if (original.Length == 0) return;
			BuildPlan(player, original, AdvisorUtils.SummarizeScience(player, data));
		});
	}

	private void BuildPlan(Player player, Tech[] original, string researching) {
		var draft = original.ToList();
		planOverlay = new ColorRect {
			Color = new("15120bbc"), MouseFilter = MouseFilterEnum.Stop, Size = background.Size
		};
		background.AddChild(planOverlay);
		var paper = new Panel { Position = new(164, 84), Size = new(696, 600) };
		var edge = new StyleBoxFlat { BgColor = new("fff1d2"), BorderColor = new("846338") };
		edge.SetBorderWidthAll(2);
		paper.AddThemeStyleboxOverride("panel", edge);
		planOverlay.AddChild(paper);

		Label Caption(string text, int font) {
			var label = new Label {
				Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
				VerticalAlignment = VerticalAlignment.Center
			};
			label.AddThemeFontSizeOverride("font_size", font);
			label.AddThemeColorOverride("font_color", new("392610"));
			return label;
		}

		Button Command(string text, int width, System.Action action, bool enabled = true) {
			var button = new Button {
				Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Pass,
				Disabled = !enabled, CustomMinimumSize = new(width, 48)
			};
			var style = new StyleBoxFlat { BgColor = new("155635") };
			button.AddThemeStyleboxOverride("normal", style);
			button.AddThemeStyleboxOverride("disabled", new StyleBoxFlat { BgColor = new("e4d6b7") });
			button.AddThemeColorOverride("font_color", Colors.White);
			button.AddThemeColorOverride("font_disabled_color", new("796e58"));
			button.Pressed += action;
			return button;
		}

		var title = Caption(Tr("Research queue"), 22);
		title.Position = new(20, 12);
		title.Size = new(656, 32);
		paper.AddChild(title);
		var help = Caption(Tr("The first project is in progress. Keep prerequisites ahead of the technologies that need them."), 16);
		help.Position = new(20, 48);
		help.Size = new(656, 60);
		paper.AddChild(help);
		var scroll = new ScrollContainer {
			Position = new(20, 116), Size = new(656, 398), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		paper.AddChild(scroll);
		var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		list.AddThemeConstantOverride("separation", 6);
		scroll.AddChild(list);
		var cancel = Command(Tr("Cancel"), 172, () => ClosePlan());
		cancel.Position = new(20, 532);
		paper.AddChild(cancel);
		var apply = Command(Tr("Apply"), 172, () => {
			new MsgReviseResearchQueue(original, draft.ToArray()).send();
			ClosePlan();
		});
		apply.Position = new(504, 532);
		paper.AddChild(apply);

		void Refresh() {
			int offset = scroll.ScrollVertical;
			foreach (Node child in list.GetChildren()) {
				list.RemoveChild(child);
				child.QueueFree();
			}
			apply.Disabled = original.SequenceEqual(draft) || !player.CanReviseResearchQueue(draft);
			for (int i = 0; i < draft.Count; i++) {
				var row = new HBoxContainer { CustomMinimumSize = new(0, 52) };
				row.AddThemeConstantOverride("separation", 8);
				list.AddChild(row);
				Tech tech = draft[i];
				string text = i == 0 ? researching : TrName(tech.Name);
				var dependent = draft.FirstOrDefault(t => t.Prerequisites.Contains(tech));
				if (i > 0 && dependent != null)
					text += "\n" + TrFormat("Required for {0}", TrName(dependent.Name));
				var label = Caption($"{i + 1}.  {text}", 16);
				label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
				label.SizeFlagsVertical = SizeFlags.Fill;
				row.AddChild(label);
				if (i == 0) {
					label.AddThemeColorOverride("font_color", new("155635"));
					continue;
				}

				void Edit(string name, int delta) {
					var candidate = draft.ToList();
					int target = i + delta;
					if (delta == 0) candidate.RemoveAt(i);
					else if (target > 0 && target < draft.Count)
						(candidate[i], candidate[target]) = (candidate[target], candidate[i]);
					bool allowed = target > 0 && target < draft.Count && player.CanReviseResearchQueue(candidate);
					row.AddChild(Command(name, delta == 0 ? 116 : 64, () => {
						draft = candidate;
						Refresh();
					}, allowed));
				}
				Edit("↑", -1);
				Edit("↓", 1);
				Edit(Tr("Remove"), 0);
			}
			if (offset > 0) scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
		}
		Refresh();
	}
}
