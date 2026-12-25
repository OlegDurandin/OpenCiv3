using C7GameData.Save;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

// Store stable ruleset names, never IDs or references into a saved game.
internal record TouchProductionTemplate(string City, ProductionOrder[] Orders) {
	internal static TouchProductionTemplate Read(string path) {
		try {
			if (!File.Exists(path)) return null;
			var plan = JsonSerializer.Deserialize(File.ReadAllBytes(path), TemplateJson.Default.TouchProductionTemplate);
			return plan?.Orders is { Length: > 0 } && !string.IsNullOrEmpty(plan.City)
				&& plan.Orders.All(o => !string.IsNullOrEmpty(o?.Name) && Enum.IsDefined(o.Type)) ? plan : null;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
			return null;
		}
	}

	internal bool Write(string path) {
		try {
			File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(this, TemplateJson.Default.TouchProductionTemplate));
			File.Move(path + ".tmp", path, overwrite: true);
			return true;
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			return false;
		}
	}
}

[JsonSerializable(typeof(TouchProductionTemplate))]
internal partial class TemplateJson : JsonSerializerContext { }
