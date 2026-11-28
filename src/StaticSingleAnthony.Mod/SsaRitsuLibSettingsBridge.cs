using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using STS2RitsuLib.Settings;
using STS2RitsuLib.Utils.Persistence;

namespace StaticSingleAnthony.Mod;

/// <summary>
/// Direct compile-time integration with RitsuLib Settings UI (<c>STS2-RitsuLib.Settings</c>),
/// reusing RitsuLib's shared UI infrastructure cleanly.
/// </summary>
internal static class SsaRitsuLibSettingsBridge
{
    private const string ModId = "StaticSingleAnthony";
    internal static bool IsRegistered { get; private set; }

    private static bool IsChinese => LocManager.Instance?.Language is "zhs" or "zht";
    private static string L(string zh, string en) => IsChinese ? zh : en;
    private static ModSettingsText Txt(Func<string> resolver) => ModSettingsText.Dynamic(resolver);

    internal static bool TryRegister()
    {
        if (IsRegistered) return true;
        try
        {
            ModSettingsRegistry.Register(ModId, page => page
                .WithModDisplayName(Txt(() => L("StaticSingleAnthony (东尼SSA)", "StaticSingleAnthony (SSA)")))
                .WithTitle(Txt(() => L("StaticSingleAnthony 设置", "StaticSingleAnthony Settings")))
                .WithDescription(Txt(() => L(
                    "配置 Region-SSA 卡牌合成自由度、随机卡图以及原版卡牌 SSA 视觉重排选项。",
                    "Configure Region-SSA synthesis freedom mode, portrait selection, and visual-only vanilla description rewriting.")))
                .AddSection("synthesis", sec => sec
                    .WithTitle(Txt(() => L("总开关与合成", "Master Switch & Synthesis")))
                    .WithDescription(Txt(() => L(
                        "控制是否启用 SSA 随机牌库，以及下一局新生成卡池的组合自由度与卡图选取方式。",
                        "Controls whether SSA random cards are active, plus synthesis freedom and portrait selection.")))
                    .AddToggle(
                        "enable_random_cards",
                        Txt(() => L("启用随机卡牌", "Enable Random Cards")),
                        ModSettingsBindings.Callback(
                            ModId,
                            "enable_random_cards",
                            () => SsaModSettings.EnableRandomCards,
                            v => SsaModSettings.EnableRandomCards = v,
                            SsaModSettings.Save,
                            SaveScope.Global),
                        Txt(() => L(
                            "关闭后开新局与百科大全均使用原版卡牌，无需卸载 Mod 即可正常游玩原版（局外生效，旧随机卡牌存档仍可继续）。",
                            "When off, new runs and the Compendium use pure vanilla cards without uninstalling the mod (existing SSA saves still load).")))
                    .AddToggle(
                        "free_chaos",
                        Txt(() => L("自由混沌模式 (FreeChaos)", "Free Chaos Mode")),
                        ModSettingsBindings.Callback(
                            ModId,
                            "free_chaos",
                            () => SsaModSettings.FreeChaos,
                            v => SsaModSettings.FreeChaos = v,
                            SsaModSettings.Save,
                            SaveScope.Global),
                        Txt(() => L(
                            "开启后解除角色严格白名单与固定原型配方约束，允许更自由跨机制重组（下一局生效）。",
                            "Lifts strict character allowlists and curated-only constraints for freer cross-mechanic synthesis (takes effect next run).")))
                    .AddToggle(
                        "random_portraits",
                        Txt(() => L("随机卡图", "Random Portraits")),
                        ModSettingsBindings.Callback(
                            ModId,
                            "random_portraits",
                            () => SsaModSettings.RandomPortraits,
                            v => SsaModSettings.RandomPortraits = v,
                            SsaModSettings.Save,
                            SaveScope.Global),
                        Txt(() => L(
                            "开启后允许同语义分组内从更广范围的卡图变体中随机挑选卡图（下一局生效）。",
                            "Allows broader random portrait variants within ranked semantic groups (takes effect next run)."))))
                .AddSection("display", sec => sec
                    .WithTitle(Txt(() => L("卡面显示", "Card Display")))
                    .WithDescription(Txt(() => L(
                        "纯视觉设置，不会改变原版卡牌的实际战斗效果、存档或联机一致性。",
                        "Visual-only options that never alter vanilla card execution, saves, or multiplayer determinism.")))
                    .AddToggle(
                        "rewrite_vanilla_cards",
                        Txt(() => L("按照 SSA 规则重绘原版卡面（分解仅作参考）", "Rewrite Vanilla Descriptions via SSA (Reference Only)")),
                        ModSettingsBindings.Callback(
                            ModId,
                            "rewrite_vanilla_cards",
                            () => SsaModSettings.RewriteVanillaCardDescriptions,
                            v => SsaModSettings.RewriteVanillaCardDescriptions = v,
                            SsaModSettings.Save,
                            SaveScope.Global),
                        Txt(() => L(
                            "仅作参考：按 StaticSingleAnthony SSA 分解规则重绘原版卡面描述，可能存在细微误差，不影响原版卡牌的实际效果（即时生效）。",
                            "Reference only: renders vanilla cards via SSA decomposition phrasing (may have minor discrepancies) without affecting actual gameplay.")))
                    .AddToggle(
                        "show_internal_ir_tip",
                        Txt(() => L("显示卡牌内部 ID 与 SSA IR 提示", "Show Internal ID & SSA IR HoverTip")),
                        ModSettingsBindings.Callback(
                            ModId,
                            "show_internal_ir_tip",
                            () => SsaModSettings.ShowInternalIrHoverTip,
                            v => SsaModSettings.ShowInternalIrHoverTip = v,
                            SsaModSettings.Save,
                            SaveScope.Global),
                        Txt(() => L(
                            "开启后，在卡牌悬停提示旁像关键词一样额外显示一张提示卡，查看该牌的内部 ID 与紧凑 SSA IR 表示（即时生效）。",
                            "When enabled, displays an extra hover tip alongside keywords showing the card's internal ID and compact SSA IR (takes effect immediately).")))));

            IsRegistered = true;
            Log.Info("[StaticSingleAnthony] Registered Mod Settings page with RitsuLib.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"[StaticSingleAnthony] RitsuLib Settings registration failed: {ex.InnerException?.Message ?? ex.Message}");
            return false;
        }
    }
}
