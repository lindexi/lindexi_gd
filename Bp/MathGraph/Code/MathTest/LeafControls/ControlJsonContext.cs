using System.Text.Json.Serialization;

namespace MathGraph.LeafControls;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ControlRow[]))]
internal sealed partial class ControlJsonContext : JsonSerializerContext;
