using Godot;
using MegaCrit.Sts2.Core.Models;
using StaticSingleAnthony.Core;

namespace StaticSingleAnthony.Mod;

public abstract class SsaManagedCardPoolModel : CardPoolModel
{
    protected abstract string HostCharacterId { get; }

    public override string Title => HostCharacterId;
    public override string EnergyColorName => SsaRunManager.GetRegistration(HostCharacterId)?.EnergyColorName ?? HostCharacterId;
    public override string CardFrameMaterialPath => SsaRunManager.GetRegistration(HostCharacterId)?.CardFrameMaterialPath ?? "card_frame_colorless";
    public override Color DeckEntryCardColor => SsaRunManager.GetRegistration(HostCharacterId)?.DeckEntryCardColor ?? new Color("A3A3A3FF");
    public override Color EnergyOutlineColor => SsaRunManager.GetRegistration(HostCharacterId)?.EnergyOutlineColor ?? new Color("5C5440");
    public override bool IsColorless => SsaRunManager.GetRegistration(HostCharacterId)?.IsColorless ?? false;

    protected override CardModel[] GenerateAllCards()
    {
        var host = SsaRunManager.GetHost(HostCharacterId);
        if (host is null) return [];
        return host.SlotTypes
            .Take(host.SlotCards.Length)
            .Select(type => ModelDb.GetById<CardModel>(ModelDb.GetId(type)))
            .ToArray();
    }
}

public sealed class SsaIroncladCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "ironclad"; }
public sealed class SsaSilentCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "silent"; }
public sealed class SsaDefectCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "defect"; }
public sealed class SsaNecrobinderCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "necrobinder"; }
public sealed class SsaRegentCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "regent"; }
public sealed class SsaFoolCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "fool"; }
public sealed class SsaColorlessCardPool : SsaManagedCardPoolModel { protected override string HostCharacterId => "colorless"; }

public abstract class SsaExternalBankCardPool : SsaManagedCardPoolModel
{
    protected abstract int BankIndex { get; }
    protected override string HostCharacterId => SsaCardRegistry.GetBankCharacterId(BankIndex) ?? $"__ext_unbound_{BankIndex}";
}

public sealed class SsaExternalBank0CardPool : SsaExternalBankCardPool { protected override int BankIndex => 0; }
public sealed class SsaExternalBank1CardPool : SsaExternalBankCardPool { protected override int BankIndex => 1; }
public sealed class SsaExternalBank2CardPool : SsaExternalBankCardPool { protected override int BankIndex => 2; }

public static class SsaCardRegistry
{
    private static readonly string?[] BankCharacterIds = new string?[3];
    private static readonly Type[] ExternalBankPoolTypes =
    [
        typeof(SsaExternalBank0CardPool),
        typeof(SsaExternalBank1CardPool),
        typeof(SsaExternalBank2CardPool)
    ];

    public static IReadOnlyList<Type> IroncladTypes { get; } = TypesAssignableFrom<SsaIroncladCardModel>();
    public static IReadOnlyList<Type> SilentTypes { get; } = TypesAssignableFrom<SsaSilentCardModel>();
    public static IReadOnlyList<Type> DefectTypes { get; } = TypesAssignableFrom<SsaDefectCardModel>();
    public static IReadOnlyList<Type> NecrobinderTypes { get; } = TypesAssignableFrom<SsaNecrobinderCardModel>();
    public static IReadOnlyList<Type> RegentTypes { get; } = TypesAssignableFrom<SsaRegentCardModel>();
    public static IReadOnlyList<Type> FoolTypes { get; } = TypesAssignableFrom<SsaFoolCardModel>();
    public static IReadOnlyList<Type> ColorlessTypes { get; } = TypesAssignableFrom<SsaColorlessCardModel>();

    private static readonly IReadOnlyList<Type>[] ExternalBankSlotTypes =
    [
        TypesAssignableFrom<SsaExtBank0CardModel>(),
        TypesAssignableFrom<SsaExtBank1CardModel>(),
        TypesAssignableFrom<SsaExtBank2CardModel>()
    ];

    public static int TotalBuiltInSlots =>
        IroncladTypes.Count + SilentTypes.Count + DefectTypes.Count +
        NecrobinderTypes.Count + RegentTypes.Count + FoolTypes.Count + ColorlessTypes.Count;

    public static string? GetBankCharacterId(int bankIndex) =>
        (uint)bankIndex < (uint)BankCharacterIds.Length ? BankCharacterIds[bankIndex] : null;

    public static (Type PoolType, IReadOnlyList<Type> SlotTypes) AllocateExternalBank(string characterId, int requiredSlots)
    {
        for (var i = 0; i < BankCharacterIds.Length; i++)
        {
            if (BankCharacterIds[i] is not null) continue;
            if (requiredSlots > ExternalBankSlotTypes[i].Count)
            {
                throw new InvalidOperationException(
                    $"External character '{characterId}' requested {requiredSlots} slots, exceeding host bank capacity {ExternalBankSlotTypes[i].Count}. Supply CustomCardSlotTypes/CustomSsaCardPoolType instead.");
            }
            BankCharacterIds[i] = characterId;
            return (ExternalBankPoolTypes[i], ExternalBankSlotTypes[i].Take(requiredSlots).ToArray());
        }
        throw new InvalidOperationException(
            $"All {BankCharacterIds.Length} built-in external character banks are occupied. Supply CustomCardSlotTypes and CustomSsaCardPoolType.");
    }

    private static IReadOnlyList<Type> TypesAssignableFrom<TBase>() where TBase : SsaCardModel =>
        typeof(SsaCardModel).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(TBase).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();
}
