using System.Text.Json.Serialization;

namespace Par2Manager.Core.Catalog;

/// <summary>
/// Source-generated JSON metadata for root.json and events.jsonl, so reading and writing them does not depend on
/// reflection that trimming could remove. The naming and enum options stay with each file's JsonSerializerOptions.
/// </summary>
[JsonSerializable(typeof(RootConfig))]
[JsonSerializable(typeof(CatalogEvent))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;
