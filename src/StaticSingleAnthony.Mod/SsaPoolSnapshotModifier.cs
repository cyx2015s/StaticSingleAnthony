using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Hidden Marker modifier persisted in STS2 saves, multiplayer lobbies, and run history
/// to store compressed full SsaCard IR snapshots for active card pools.
/// </summary>
public sealed class SsaPoolSnapshotModifier : ModifierModel
{
    [SavedProperty]
    public string PoolSnapshot { get; set; } = string.Empty;

    public override bool ShouldReceiveCombatHooks => false;
}
