using System;
using System.Collections.Generic;
using C7Engine;
using C7GameData;
using Godot;
using static C7GameData.EraUtils;
using static Localization;

public partial class TechBox : TextureButton {
	private readonly Tech tech;
	internal Tech Technology => tech;
	private TechState techState;

	private FontFile smallFont = new();
	private Theme smallFontTheme = new();
	private int smallFontSize = 11;

	private Label techNameLabel;
	internal string PencilSummary { get; private set; }

	private int queueNumber;

	public enum TechState {
		// This tech is known to the player.
		kKnown,
		// The player is actively researching this tech.
		kInProgress,
		// The player could research this tech.
		kPossible,
		// The player needs to research the prerequisites before this tech can
		// be researched.
		kBlocked,
		// The player has queued this tech for research.
		kQueued,
	}

	public TechBox(Tech tech, TechState techState, int queueNumber = 0) {
		this.tech = tech;
		this.techState = techState;
		this.queueNumber = queueNumber;
	}

	public override void _Ready() {
		smallFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf");

		if (!tech.RequiredForEraAdvancement)
			smallFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Italic.ttf");

		Player player = EngineStorage.GetUIController();
		if (tech.id == player.currentlyResearchedTech)
			smallFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Bold.ttf");

		smallFontTheme.DefaultFont = smallFont;
		smallFontTheme.SetColor("font_color", "Label", Colors.Black);
		smallFontTheme.SetFontSize("font_size", "Label", smallFontSize);

		TechEffects effects = new(EngineStorage.gameData, tech, player.civilization);
		int techBoxSizeCost = effects.Units.Count + effects.Buildings.Count + effects.WorkerActions.Count + effects.ObsoleteBuildings.Count;
		string techBoxSize = CostToStringKey(techBoxSizeCost);
		string era = CalculateTechEraTexture(tech.EraCivilopediaName);

		ImageTexture knownTechBox = TextureLoader.Load($"tech_boxes.known.{era}.{techBoxSize}");
		ImageTexture inProgressTechBox = TextureLoader.Load($"tech_boxes.in_progress.{era}.{techBoxSize}");
		ImageTexture possibleTechBox = TextureLoader.Load($"tech_boxes.possible.{era}.{techBoxSize}");
		ImageTexture blockedTechBox = TextureLoader.Load($"tech_boxes.blocked.{era}.{techBoxSize}");

		TextureNormal = techState switch {
			TechState.kKnown => knownTechBox,
			TechState.kInProgress => inProgressTechBox,
			TechState.kPossible => possibleTechBox,
			TechState.kBlocked => blockedTechBox,
			TechState.kQueued => inProgressTechBox,
			_ => throw new ArgumentOutOfRangeException("Invalid tech state")
		};

		ImageTexture techIconTexture = TextureLoader.Load("tech_icons.small", tech, useCache: true);
		TextureRect icon = new() { Texture = techIconTexture, MouseFilter = MouseFilterEnum.Ignore };
		icon.SetPosition(new Vector2(12, 32));
		AddChild(icon);

		// Figure out how many characters can fit in the tech box's width.
		// We use this for truncation when creating the label below.
		//
		// We could be calculating this every time based on the font size,
		// but I don't think it's worth the computation cost
		// a larger char length, means a smaller Tech name (more chars will be truncated)
		float averageCharLength = 6.0f;
		int boxBorderWidth = 16;
		int charLimitOfCurrentBox = (int)((TextureNormal.GetWidth() - boxBorderWidth) / averageCharLength);

		int estimatedTurns = player.EstimateTurnsToResearch(EngineStorage.gameData, tech);
		string estimatedTurnsString = estimatedTurns > 50 ? Tr("(-- turns)") : TrPlural("({0} turn)", "({0} turns)", estimatedTurns);

		string techName = TrName(tech.Name);
		string prepend = techState is TechState.kInProgress or TechState.kQueued ? $"{queueNumber}." : "";

		if (techState is TechState.kInProgress) {
			techName = $"{prepend} {TrName(tech.Name)} {estimatedTurnsString}";
		} else if (techState is TechState.kQueued) {
			techName = $"{prepend} {TrName(tech.Name)}";
		} else if (techState is TechState.kPossible) {
			techName = $"{TrName(tech.Name)} {estimatedTurnsString}";
		}

		UpdateLabelTheme();

		techNameLabel = new() {
			Text = techName.Length > charLimitOfCurrentBox ? techName[..Math.Max(0, charLimitOfCurrentBox - 1)] + "…" : techName,
			OffsetLeft = 12,
			OffsetTop = 13,
			Theme = smallFontTheme,
		};

		TooltipText = techName + "\n" + Tr("Right-click for technology details");
		if (TouchUI.Enabled) {
			// Measure the actual localized title; keep the research time visible
			// even when the name needs an ellipsis.
			TooltipText = "";
			techNameLabel.ClipText = true;
			techNameLabel.Size = new(TextureNormal.GetWidth() - 23, 18);
			string suffix = techState is TechState.kInProgress or TechState.kPossible ? " " + estimatedTurnsString : "";
			string title = techName[..(techName.Length - suffix.Length)];
			if (smallFont.GetStringSize(techName, fontSize: smallFontSize).X > techNameLabel.Size.X) {
				while (title.Length > 0 && smallFont.GetStringSize(title + "…" + suffix, fontSize: smallFontSize).X > techNameLabel.Size.X)
					title = title[..^1];
				techNameLabel.Text = title.TrimEnd() + "…" + suffix;
			} else techNameLabel.Text = techName;
			AddToGroup("pencil_tech");
			PencilSummary = CodexCatalog.TechnologySummary(techName, tech, effects);
		}
		this.MouseEntered += ShowTooltip;
		this.MouseExited += UpdateLabelTheme;

		int offsetX = techIconTexture.GetWidth() + 7;
		int offsetY = 0;

		List<ImageTexture> techEffects = TechEffectTextures(effects);

		for (int i = 0; i < techEffects.Count; i++) {
			TextureRect tr = new() { Texture = techEffects[i], MouseFilter = MouseFilterEnum.Ignore };
			tr.SetPosition(new Vector2(12 + offsetX, 32 + offsetY));
			AddChild(tr);

			if (techBoxSizeCost > 4) {
				if (i == 2) {
					offsetX = 7;
					offsetY += techIconTexture.GetHeight() + 1;
				}
			}

			offsetX += (int)tr.GetSize().X + 1;
		}

		AddChild(techNameLabel);

		if (!tech.RequiredForEraAdvancement) {
			TextureRect notRequired = new() { Texture = TextureLoader.Load("tech_boxes.non_required"), MouseFilter = MouseFilterEnum.Ignore, };
			notRequired.SetPosition(new Vector2(TextureNormal.GetWidth() - 20, 0));
			AddChild(notRequired);
		}
	}

	private void ShowTooltip() {
		smallFontTheme.SetColor("font_color", "Label", new Color(0.71f, 0.35f, 0.13f));

		var customTheme = new Theme();
		customTheme.SetStylebox("panel", "TooltipPanel", TemporaryPopup.InfoStyleBox());
		customTheme.SetColor("font_color", "TooltipLabel", Colors.Black);
		customTheme.SetFontSize("font_size", "TooltipLabel", 12);
		this.Theme = customTheme;
	}

	private void UpdateLabelTheme() {
		Color color = Colors.Black;
		bool isTechEraBeyondPlayerEra = GetEraIndex(tech.EraCivilopediaName) > GetEraIndex(EngineStorage.GetUIController().eraCivilopediaName);

		if (techState is TechState.kKnown)
			color = Colors.MediumBlue;
		else if (techState is TechState.kQueued or TechState.kInProgress)
			color = Colors.RoyalBlue;
		else if (techState is TechState.kPossible)
			color = Colors.DarkOliveGreen;
		else if (isTechEraBeyondPlayerEra)
			color = Colors.DimGray;

		smallFontTheme.SetColor("font_color", "Label", color);
	}

	private static List<ImageTexture> TechEffectTextures(TechEffects effects) {
		List<ImageTexture> textures = new();
		foreach (UnitPrototype unit in effects.Units) {
			textures.Add(TextureLoader.LoadByPath(unit.art.pediaArt.small));
		}
		foreach (Terraform terraform in effects.WorkerActions) {
			textures.Add(TextureLoader.Load($"{terraform.ButtonTexture}.normal"));
		}
		return textures;
	}

	private string CostToStringKey(int cost) {
		// at best the large container fits 6 items
		if (cost is > 4 and <= 6) {
			return "large";
		} else if (cost > 3) {
			return "long";
		} else if (cost > 1) {
			return "medium";
		} else {
			return "small";
		}
	}

	private string CalculateTechEraTexture(string techEra) {
		return techEra switch {
			ANCIENT_TIMES_CVLPD => "ancient",
			MIDDLE_AGES_CVLPD => "middle",
			INDUSTRIAL_AGE_CVLPD => "industrial",
			MODERN_ERA_CVLPD => "modern",
			_ => "ancient"
		};
	}
}
