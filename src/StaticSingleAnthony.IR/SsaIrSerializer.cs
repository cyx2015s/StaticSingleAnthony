using System.Text.Json;
using System.Text.Json.Serialization;

namespace StaticSingleAnthony.IR;

/// <summary>
/// Deterministic polymorphic JSON serializer for SsaCard IR graphs and nested expressions.
/// Ensures saved cards survive cross-version RNG, synthesizer, or catalog weight changes.
/// </summary>
public static class SsaIrSerializer
{
    public static JsonSerializerOptions DefaultOptions { get; } = CreateOptions();

    public static JsonSerializerOptions CreateOptions()
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            IgnoreReadOnlyProperties = true,
            AllowOutOfOrderMetadataProperties = true
        };
        opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return opts;
    }

    public static string SerializeCard(SsaCard card) =>
        JsonSerializer.Serialize(card, DefaultOptions);

    public static SsaCard DeserializeCard(string json) =>
        JsonSerializer.Deserialize<SsaCard>(json, DefaultOptions)
        ?? throw new JsonException("Deserialized SsaCard was null.");
}
