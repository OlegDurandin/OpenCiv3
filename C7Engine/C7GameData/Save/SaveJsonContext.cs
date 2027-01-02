using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace C7GameData.Save;

// Keep the generated metadata across turns. A compact UTF-8 stream also
// avoids allocating a second, map-sized byte array for each checkpoint.
internal static class IosSaveJson {
	internal static readonly JsonSerializerOptions Options = SaveJsonContext.CreateOptions(indented: false);

	internal static SaveGame Read(string path) {
		using var file = System.IO.File.OpenRead(path);
		// File.ReadAllText used to accept BOM-marked UTF-16 and UTF-32 saves.
		int first = file.ReadByte();
		file.Position = 0;
		if (first is 0xFF or 0xFE or 0) {
			using var reader = new System.IO.StreamReader(file);
			return JsonSerializer.Deserialize<SaveGame>(reader.ReadToEnd(), Options);
		}
		return JsonSerializer.Deserialize<SaveGame>(file, Options);
	}
}

// The iOS runtime cannot generate serializers or construct generic enum
// converters at run time. Keep the desktop format, including camel-case flags.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
	IncludeFields = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SaveGame))]
[JsonSerializable(typeof(List<List<int>>))]
[JsonSerializable(typeof(SaveBuilding.Flag), TypeInfoPropertyName = "BuildingFlag")]
[JsonSerializable(typeof(HashSet<SaveBuilding.Flag>), TypeInfoPropertyName = "BuildingFlags")]
[JsonSerializable(typeof(SaveTech.Flag), TypeInfoPropertyName = "TechFlag")]
[JsonSerializable(typeof(HashSet<SaveTech.Flag>), TypeInfoPropertyName = "TechFlags")]
[JsonSerializable(typeof(SaveUnitPrototype.Flag), TypeInfoPropertyName = "UnitPrototypeFlag")]
[JsonSerializable(typeof(HashSet<SaveUnitPrototype.Flag>), TypeInfoPropertyName = "UnitPrototypeFlags")]
internal partial class SaveJsonContext : JsonSerializerContext {
	internal static JsonSerializerOptions CreateOptions(bool indented = true) {
		var options = new JsonSerializerOptions {
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			WriteIndented = indented,
			IncludeFields = true,
			Converters = { new Json2DArrayConverter(), new IDJsonConverter() },
			TypeInfoResolver = Default.WithAddedModifier(TypeInfoResolver.IgnoreDefaultValues)
		};
		// MoonSharp also requests an array of each registered enum via
		// Enum.GetValues(Type). Statically root those array types here.
		void Add<T>() where T : struct, Enum {
			_ = Enum.GetValues<T>();
			options.Converters.Add(new JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase));
		}
		Add<AIData.DefenderAIData.DefenderGoal>();
		Add<AIData.SettlerAIData.SettlerGoal>();
		Add<AirDefense.Outcome>();
		Add<AnimatedEffect>();
		Add<AnimationEnding>();
		Add<Attitude.Band>();
		Add<BarbarianActivity>();
		Add<BuildingSales.Refusal>();
		Add<City.Mood>();
		Add<CityResident.Mood>();
		Add<Civilization.Trait>();
		Add<Civilization.BuildKind>();
		Add<CombatResult>();
		Add<CombatRole>();
		Add<DealDetails>();
		Add<DealSubType>();
		Add<DealType>();
		Add<Demographics.Measure>();
		Add<DiplomacyText.Role>();
		Add<Espionage.Agent>();
		Add<Espionage.Mission>();
		Add<Espionage.Risk>();
		Add<ForeignRelations.Link>();
		Add<MilitaryReport.Balance>();
		Add<MilitaryReport.Topic>();
		Add<MilitaryReport.Counsel>();
		Add<Gender>();
		Add<ReplayKind>();
		Add<Government.CorruptionType>();
		Add<Government.HurryProductionType>();
		Add<GovernorFocus>();
		Add<InflowYield>();
		Add<MapUnit.AnimatedAction>();
		Add<MapUnit.AutomationMode>();
		Add<MapUnit.BombardTarget>();
		Add<MapUnit.Intent>();
		Add<MapUnit.SentryMode>();
		Add<Player.MilitaryStrength>();
		Add<Negotiation.Response>();
		Add<ResourceCategory>();
		Add<ProducibleType>();
		Add<SaveBuilding.Flag>();
		Add<SaveBuilding.WonderFlag>();
		Add<SaveTech.Flag>();
		Add<SaveUnitPrototype.Flag>();
		Add<TerraformKey>();
		Add<TerrainImprovement.Layer>();
		Add<TerrainType.Civ3FoliageAction>();
		Add<Tile.YieldType>();
		Add<TileDirection>();
		Add<TimeUnit>();
		Add<UnitAction>();
		Add<UnitAI.Result>();
		Add<C7Engine.WorldCharacteristics.Landform>();
		Add<C7Engine.WorldCharacteristics.Temperature>();
		Add<C7Engine.WorldCharacteristics.OceanCoverage>();
		Add<C7Engine.WorldCharacteristics.Age>();
		Add<C7Engine.WorldCharacteristics.Climate>();
		return options;
	}
}
