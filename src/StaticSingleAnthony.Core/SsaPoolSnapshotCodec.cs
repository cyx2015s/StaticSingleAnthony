using System.IO.Compression;
using System.Text;
using System.Text.Json;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

public sealed record SsaSavedCardSlot(
    int Slot,
    SsaCard BaseCard,
    SsaCard? UpgradedCard = null);

public sealed record SsaSavedCharacterPool(
    string CharacterId,
    IReadOnlyList<SsaSavedCardSlot> Cards);

public sealed record SsaPoolSnapshotEnvelope(
    int SchemaVersion,
    int Seed,
    string FreedomMode,
    IReadOnlyList<string> ActiveCharacters,
    IReadOnlyList<SsaSavedCharacterPool> Pools,
    string ModVersion = "0.2.0");

public sealed record SsaSnapshotRestoreResult(
    bool Success,
    int SavedSchemaVersion,
    string SavedModVersion,
    int RestoredCards,
    int RejectedCards,
    string? Error = null);

/// <summary>
/// Versioned GZip+Base64 snapshot codec for persisting full generated SSA IR card pools.
/// Because complete SsaCard ASTs are stored directly rather than regenerating from RNG seed,
/// saved runs keep exact card semantics even across mod updates that alter RNG or weights.
/// </summary>
public static class SsaPoolSnapshotCodec
{
    public const int CurrentSchemaVersion = 1;
    public const int MinimumSupportedSchemaVersion = 1;
    public const string PayloadPrefix = "SSA1:";

    private static readonly JsonSerializerOptions JsonOptions = SsaIrSerializer.CreateOptions();

    public static string Encode(SsaPoolSnapshotEnvelope envelope)
    {
        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        var rawBytes = Encoding.UTF8.GetBytes(json);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(rawBytes, 0, rawBytes.Length);
        }
        return PayloadPrefix + Convert.ToBase64String(output.ToArray());
    }

    public static bool TryDecode(
        string? payload,
        out SsaPoolSnapshotEnvelope? envelope,
        out string? error)
    {
        envelope = null;
        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "Empty SSA pool snapshot payload.";
            return false;
        }
        if (!payload.StartsWith(PayloadPrefix, StringComparison.Ordinal))
        {
            error = $"Unsupported SSA snapshot prefix (expected '{PayloadPrefix}').";
            return false;
        }

        try
        {
            var compressed = Convert.FromBase64String(payload[PayloadPrefix.Length..]);
            using var input = new MemoryStream(compressed);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            gzip.CopyTo(decoded);
            var json = Encoding.UTF8.GetString(decoded.ToArray());
            var parsed = JsonSerializer.Deserialize<SsaPoolSnapshotEnvelope>(json, JsonOptions);
            if (parsed is null)
            {
                error = "Deserialized snapshot envelope was null.";
                return false;
            }
            if (parsed.SchemaVersion < MinimumSupportedSchemaVersion || parsed.SchemaVersion > CurrentSchemaVersion)
            {
                error = $"Unsupported SSA snapshot schema version {parsed.SchemaVersion} (supported {MinimumSupportedSchemaVersion}..{CurrentSchemaVersion}).";
                return false;
            }
            if (parsed.Pools is null)
            {
                error = "Snapshot envelope missing Pools.";
                return false;
            }
            envelope = parsed;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed to decode SSA pool snapshot: {ex.Message}";
            return false;
        }
    }

    public static SsaPoolSnapshotEnvelope CompactForHistory(
        SsaPoolSnapshotEnvelope source,
        IReadOnlySet<string> referencedModelEntryIds,
        IReadOnlyDictionary<string, Func<int, string>>? slotModelIdResolvers = null)
    {
        var compactedPools = new List<SsaSavedCharacterPool>();
        foreach (var pool in source.Pools)
        {
            var kept = new List<SsaSavedCardSlot>();
            foreach (var entry in pool.Cards)
            {
                var shellMatch = referencedModelEntryIds.Contains(entry.BaseCard.Shell.Id);
                var resolverMatch = slotModelIdResolvers is not null
                    && slotModelIdResolvers.TryGetValue(pool.CharacterId, out var fn)
                    && referencedModelEntryIds.Contains(fn(entry.Slot));
                if (shellMatch || resolverMatch)
                    kept.Add(entry);
            }
            if (kept.Count > 0)
                compactedPools.Add(new SsaSavedCharacterPool(pool.CharacterId, kept));
        }

        return source with { Pools = compactedPools };
    }
}
