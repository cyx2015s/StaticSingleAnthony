using Godot;
using MegaCrit.Sts2.Core.Models;

namespace StaticSingleAnthony.Mod;

public sealed class SsaIroncladCardPool : CardPoolModel
{
    public override string Title => "ironclad";
    public override string EnergyColorName => "ironclad";
    public override string CardFrameMaterialPath => "card_frame_red";
    public override Color DeckEntryCardColor => new("D62000");
    public override Color EnergyOutlineColor => new("802020");
    public override bool IsColorless => false;

    protected override CardModel[] GenerateAllCards() => SsaCardRegistry.IroncladTypes
        .Select(type => ModelDb.GetById<CardModel>(ModelDb.GetId(type)))
        .ToArray();
}

public static class SsaCardRegistry
{
    public const int SlotCount = 60;

    public static IReadOnlyList<Type> IroncladTypes { get; } = typeof(SsaIroncladCard000).Assembly.GetTypes()
        .Where(t => !t.IsAbstract && t.BaseType == typeof(SsaCardModel) && t.Name.StartsWith("SsaIroncladCard", StringComparison.Ordinal))
        .OrderBy(t => t.Name, StringComparer.Ordinal)
        .ToArray();
}
