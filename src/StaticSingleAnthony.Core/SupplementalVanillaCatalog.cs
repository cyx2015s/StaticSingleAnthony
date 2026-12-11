using System.Collections.Concurrent;
using System.Globalization;
using StaticSingleAnthony.IR;

namespace StaticSingleAnthony.Core;

/// <summary>Native reference definitions outside the single-player synthesis corpus.</summary>
internal static partial class SupplementalVanillaCatalog
{
    private sealed record Frame(string Pool, string Id, string Chinese, string English, int Cost,
        CardType Type, CardRarity Rarity, TargetMode Target, CardKeyword[] Keywords,
        int? UpgradeCost = null, CardKeyword[]? UpgradeKeywords = null, int StarCost = -1)
    {
        public string FullId => Pool + "/" + Id;
    }

    private static readonly TargetExpr Player = new TargetExpr.PlayerSelf();
    private static readonly TargetExpr Enemy = new TargetExpr.SelectedEnemy(new("%target", SsaType.Actor));
    private static readonly TargetExpr RandomEnemy = new TargetExpr.RandomEnemy();
    private static readonly SsaValue Self = new("%self", SsaType.CardRef);
    private static SsaRegion R(params SsaOp[] ops) => SsaRegion.FromOps(ops);
    private static IntExpr.Const N(int amount) => new(amount, Upgradable: false);

    private static readonly ConcurrentDictionary<string, ReferenceMechanic> Mechanics = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SsaCard> FirstUpgrades;
    internal static IReadOnlyList<VanillaCardEntry> Entries { get; }

    static SupplementalVanillaCatalog()
    {
        var frames = Frames();
        var rewards = frames.Select(frame => new VanillaCardEntry(frame.Pool.ToLowerInvariant(), frame.Id, Build(frame, 0)));
        // Ascension 5 adds this card to the starting deck after the character deck is populated.
        var bane = new CardShell("Curse/AscendersBane", "进阶之灾", "Ascender's Bane", -1, CardType.Curse, TargetMode.None,
            CardRarity.Curse, [CardKeyword.Unplayable, CardKeyword.Ethereal, CardKeyword.Eternal], [])
            { Tags = [], ExcludeFromSynthesis = true };
        Entries = [.. rewards, new VanillaCardEntry("curse", "AscendersBane", new SsaCard(bane, SsaCard.DefaultEnvironment(bane.Target), R()))
            { MaxUpgradeLevel = 0 }];
        FirstUpgrades = frames.ToDictionary(frame => frame.FullId, frame => Build(frame, 1), StringComparer.Ordinal);
    }

    internal static bool TryGetFirstUpgrade(string id, out SsaCard card) => FirstUpgrades.TryGetValue(id, out card!);

    private static SsaCard Build(Frame frame, int level)
    {
        var upgraded = level > 0;
        var tags = VanillaCardTags.For(frame.Id);
        var keywords = upgraded ? frame.UpgradeKeywords ?? frame.Keywords : frame.Keywords;
        var shell = new CardShell(frame.FullId, frame.Chinese, frame.English,
            upgraded ? frame.UpgradeCost ?? frame.Cost : frame.Cost, frame.Type, frame.Target, frame.Rarity,
            keywords, tags.Where(tag => tag is "Wah" or "Cho" or "Ki" or "Shoot").Select(tag => tag.ToLowerInvariant()).ToArray(),
            StarCost: frame.StarCost) { Tags = tags, ExcludeFromSynthesis = true };
        return new SsaCard(shell, SsaCard.DefaultEnvironment(frame.Target), SsaPrelude.FromShell(shell),
            MultiplayerPassives(frame.Id, level), MultiplayerBody(frame.Id, level));
    }

    internal static void Register(SsaExtensionRegistry registry)
    {
        RegisterMultiplayerSymbols(registry);
        foreach (var (id, handler) in Mechanics)
            registry.RegisterCustomOp("native_reference", id, handler);
    }

    // Scope and leaf nodes keep inputs and child regions typed in serialized IR. Localized
    // templates belong to the handler, so wording changes do not change structural identity.
    private static CustomOp Mechanic(string id, string zh, string en, params IntExpr[] args) =>
        MakeMechanic(id, zh, en, null, args);

    private static CustomOp Scope(string id, string zh, string en, SsaRegion body, params IntExpr[] args) =>
        MakeMechanic(id, zh, en, body, args);

    private static CustomOp RecipientScope(string id, string zh, string en, SsaRegion body) =>
        MakeMechanic(id, zh, en, body, [], recipientIsSubject: true);

    private static CustomOp MakeMechanic(string id, string zh, string en, SsaRegion? body, IntExpr[] args, bool recipientIsSubject = false)
    {
        var handler = new ReferenceMechanic(zh, en, recipientIsSubject);
        if (Mechanics.GetOrAdd(id, handler) != handler)
            throw new InvalidOperationException($"Conflicting definitions for native mechanic '{id}'.");
        var amounts = args.Select((value, index) => KeyValuePair.Create(index.ToString(CultureInfo.InvariantCulture), value))
            .ToDictionary(StringComparer.Ordinal);
        return new CustomOp("native_reference", id, amounts, new Dictionary<string, SsaValue>(), new Dictionary<string, string>(),
            Regions: body is null ? null : new Dictionary<string, SsaRegion> { ["body"] = body });
    }

    private sealed record ReferenceMechanic(string Chinese, string English, bool RecipientIsSubject) : ICustomOpHandler
    {
        public bool AllowInSynthesis => false;
        public bool PreserveWhole => true;
        public double EvaluateCost(CustomOp op, Func<SsaRegion, double> evalRegion, Func<IntExpr, double> evalInt) =>
            op.Regions is null ? 0 : evalRegion(op.Regions["body"]);

        public string RenderChinese(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
            Render(Chinese, op, fmtInt, renderRegion, chinese: true);
        public string RenderEnglish(CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion) =>
            Render(English, op, fmtInt, renderRegion, chinese: false);

        private string Render(string template, CustomOp op, Func<IntExpr, string> fmtInt, Func<SsaRegion, string> renderRegion, bool chinese)
        {
            foreach (var (key, value) in op.IntArgs)
                template = template.Replace("{" + key + "}", fmtInt(value), StringComparison.Ordinal);
            if (op.Regions is null) return template;
            var body = renderRegion(op.Regions["body"]).TrimEnd('.', '。');
            if (RecipientIsSubject)
                body = chinese ? body.Replace("你的", "自己的", StringComparison.Ordinal)
                    : body.Replace("your ", "their ", StringComparison.Ordinal);
            if (!chinese && body.Length > 1 && char.IsUpper(body[0]) && char.IsLower(body[1]))
                body = char.ToLowerInvariant(body[0]) + body[1..];
            var sentence = template.Replace("{body}", body, StringComparison.Ordinal);
            return sentence.EndsWith('.') || sentence.EndsWith('。') ? sentence : sentence + (chinese ? "。" : ".");
        }
    }
}
