using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

namespace StaticSingleAnthony.Mod;

internal static class SsaSettingsUiState
{
    internal enum OptionKind { None, EnableRandomCards, FreeChaos, RandomPortraits, RewriteVanilla, ShowInternalIrTip }

    internal const string GroupLineName = "SsaSettingsGroup";
    internal const string GroupButtonName = "SsaSettingsGroupButton";
    internal const string EnableRandomCardsLineName = "SsaOptionEnableRandomCards";
    internal const string FreeChaosLineName = "SsaOptionFreeChaos";
    internal const string RandomPortraitsLineName = "SsaOptionRandomPortraits";
    internal const string RewriteVanillaLineName = "SsaOptionRewriteVanilla";
    internal const string ShowInternalIrTipLineName = "SsaOptionShowInternalIrTip";

    internal static NFastModeTickbox? EnableRandomCardsBox { get; set; }
    internal static NFastModeTickbox? FreeChaosBox { get; set; }
    internal static NFastModeTickbox? RandomPortraitsBox { get; set; }
    internal static NFastModeTickbox? RewriteVanillaBox { get; set; }
    internal static NFastModeTickbox? ShowInternalIrTipBox { get; set; }

    internal static OptionKind ResolveKind(NFastModeTickbox instance)
    {
        var parent = instance.GetParent()?.Name.ToString();
        if (instance == EnableRandomCardsBox || parent == EnableRandomCardsLineName) return OptionKind.EnableRandomCards;
        if (instance == FreeChaosBox || parent == FreeChaosLineName) return OptionKind.FreeChaos;
        if (instance == RandomPortraitsBox || parent == RandomPortraitsLineName) return OptionKind.RandomPortraits;
        if (instance == RewriteVanillaBox || parent == RewriteVanillaLineName) return OptionKind.RewriteVanilla;
        if (instance == ShowInternalIrTipBox || parent == ShowInternalIrTipLineName) return OptionKind.ShowInternalIrTip;
        return OptionKind.None;
    }

    internal static bool GetValue(OptionKind kind) => kind switch
    {
        OptionKind.EnableRandomCards => SsaModSettings.EnableRandomCards,
        OptionKind.FreeChaos => SsaModSettings.FreeChaos,
        OptionKind.RandomPortraits => SsaModSettings.RandomPortraits,
        OptionKind.RewriteVanilla => SsaModSettings.RewriteVanillaCardDescriptions,
        OptionKind.ShowInternalIrTip => SsaModSettings.ShowInternalIrHoverTip,
        _ => false
    };

    internal static void SetValue(OptionKind kind, bool value)
    {
        switch (kind)
        {
            case OptionKind.EnableRandomCards: SsaModSettings.EnableRandomCards = value; break;
            case OptionKind.FreeChaos: SsaModSettings.FreeChaos = value; break;
            case OptionKind.RandomPortraits: SsaModSettings.RandomPortraits = value; break;
            case OptionKind.RewriteVanilla: SsaModSettings.RewriteVanillaCardDescriptions = value; break;
            case OptionKind.ShowInternalIrTip: SsaModSettings.ShowInternalIrHoverTip = value; break;
        }
    }

    internal static string ToastKey(OptionKind kind, bool value) => kind switch
    {
        OptionKind.EnableRandomCards => value ? "SSA_ENABLE_RANDOM_ON" : "SSA_ENABLE_RANDOM_OFF",
        OptionKind.FreeChaos => value ? "SSA_FREE_CHAOS_ON" : "SSA_FREE_CHAOS_OFF",
        OptionKind.RandomPortraits => value ? "SSA_RANDOM_PORTRAITS_ON" : "SSA_RANDOM_PORTRAITS_OFF",
        OptionKind.RewriteVanilla => value ? "SSA_REWRITE_VANILLA_ON" : "SSA_REWRITE_VANILLA_OFF",
        OptionKind.ShowInternalIrTip => value ? "SSA_SHOW_IR_TIP_ON" : "SSA_SHOW_IR_TIP_OFF",
        _ => ""
    };

    internal static void EnsureUiLocalizationInstalled()
    {
        var table = LocManager.Instance?.GetTable("main_menu_ui");
        if (table is null) return;
        var zh = LocManager.Instance?.Language is "zhs" or "zht";
        table.MergeWith(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SSA_SETTINGS_GROUP"] = zh ? "StaticSingleAnthony (东尼SSA)" : "StaticSingleAnthony (SSA)",
            ["SSA_SETTINGS_OPEN"] = zh ? "打开设置" : "Open Settings",
            ["SSA_SETTINGS_PAGE_TITLE"] = zh ? "StaticSingleAnthony 设置" : "StaticSingleAnthony Settings",
            ["SSA_ENABLE_RANDOM"] = zh ? "启用随机卡牌" : "Enable Random Cards",
            ["SSA_ENABLE_RANDOM_DESC"] = zh
                ? "关闭后开新局与百科大全均恢复原版卡牌，无需卸载 Mod 即可正常游玩原版（下一局生效）。"
                : "When off, new runs and Compendium use pure vanilla cards without uninstalling the mod (next run).",
            ["SSA_ENABLE_RANDOM_ON"] = zh ? "已启用随机卡牌（百科与下一局生效）。" : "Random cards enabled (Compendium & next run).",
            ["SSA_ENABLE_RANDOM_OFF"] = zh ? "已关闭随机卡牌，将使用原版卡牌。" : "Random cards disabled; vanilla cards active.",
            ["SSA_FREE_CHAOS"] = zh ? "自由混沌模式 (FreeChaos)" : "Free Chaos Mode",
            ["SSA_FREE_CHAOS_DESC"] = zh
                ? "开启后解除角色严格白名单与固定原型配方约束，允许更自由跨机制重组（下一局生效）。"
                : "Lifts strict character allowlists and curated-only constraints for freer synthesis (next run).",
            ["SSA_FREE_CHAOS_ON"] = zh ? "已开启自由混沌模式（下一局生效）。" : "Free Chaos Mode enabled (next run).",
            ["SSA_FREE_CHAOS_OFF"] = zh ? "已关闭自由混沌模式（下一局恢复默认）。" : "Free Chaos Mode disabled (next run).",
            ["SSA_RANDOM_PORTRAITS"] = zh ? "随机卡图" : "Random Portraits",
            ["SSA_RANDOM_PORTRAITS_DESC"] = zh
                ? "开启后允许同语义分组内扩大随机卡图挑选范围（下一局生效）。"
                : "Allows broader random portrait selection within semantic groups (next run).",
            ["SSA_RANDOM_PORTRAITS_ON"] = zh ? "已开启随机卡图（下一局生效）。" : "Random Portraits enabled (next run).",
            ["SSA_RANDOM_PORTRAITS_OFF"] = zh ? "已关闭随机卡图（下一局恢复）。" : "Random Portraits disabled (next run).",
            ["SSA_REWRITE_VANILLA"] = zh ? "按照 SSA 规则重绘原版卡面（分解仅作参考）" : "Rewrite Vanilla Cards via SSA (Reference Only)",
            ["SSA_REWRITE_VANILLA_DESC"] = zh
                ? "仅作参考：按 SSA 分解规则重绘原版卡面描述，可能存在细微误差，不影响原版卡牌的实际机制（即时生效）。"
                : "Reference only: renders vanilla cards via SSA phrasing (may have minor discrepancies) without altering gameplay.",
            ["SSA_REWRITE_VANILLA_ON"] = zh ? "原版卡面已切换为 SSA 描述。" : "Vanilla cards now show SSA descriptions.",
            ["SSA_REWRITE_VANILLA_OFF"] = zh ? "原版卡面已恢复原版描述。" : "Vanilla cards restored to native descriptions.",
            ["SSA_SHOW_IR_TIP"] = zh ? "显示卡牌内部 ID 与 SSA IR 提示" : "Show Internal ID & SSA IR HoverTip",
            ["SSA_SHOW_IR_TIP_DESC"] = zh
                ? "开启后，在卡牌悬停提示旁额外显示一张提示卡，展示该牌的内部 ID 与紧凑 SSA IR 表示（即时生效）。"
                : "Adds an extra hover tip alongside keywords showing each card's internal ID and compact SSA IR (immediate).",
            ["SSA_SHOW_IR_TIP_ON"] = zh ? "已开启内部 ID 与 SSA IR 悬停提示。" : "Internal ID & SSA IR hover tip enabled.",
            ["SSA_SHOW_IR_TIP_OFF"] = zh ? "已关闭内部 ID 与 SSA IR 悬停提示。" : "Internal ID & SSA IR hover tip disabled."
        });
    }

    internal static string Loc(string key)
    {
        EnsureUiLocalizationInstalled();
        return new LocString("main_menu_ui", key).GetFormattedText();
    }

    internal static NSettingsScreen? FindSettingsScreen(Node node)
    {
        for (var cur = node.GetParent(); cur is not null; cur = cur.GetParent())
            if (cur is NSettingsScreen scr) return scr;
        return null;
    }
}

/// <summary>
/// Fallback dedicated NSubmenu for environments without RitsuLib loaded.
/// </summary>
internal sealed class SsaSettingsSubmenu : NSubmenu
{
    private static WeakReference<Control>? _optionTemplate;
    private Control? _initialFocus;

    protected override Control? InitialFocusedControl => _initialFocus;

    internal static void CaptureTemplate(Control optionTemplate) =>
        _optionTemplate = new WeakReference<Control>(optionTemplate);

    public override void _Ready()
    {
        SsaSettingsUiState.EnsureUiLocalizationInstalled();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        GrowHorizontal = GrowDirection.Both;
        GrowVertical = GrowDirection.Both;

        var title = new Label
        {
            Text = SsaSettingsUiState.Loc("SSA_SETTINGS_PAGE_TITLE"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(title);
        title.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        title.OffsetTop = 35;
        title.OffsetBottom = 105;
        title.AddThemeFontSizeOverride("font_size", 34);

        var scroll = new ScrollContainer
        {
            Name = "SsaSettingsScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            AnchorLeft = 0.19f,
            AnchorRight = 0.81f,
            AnchorTop = 0,
            AnchorBottom = 1,
            OffsetTop = 115,
            OffsetBottom = -105
        };
        AddChild(scroll);

        var options = new VBoxContainer
        {
            Name = "SsaSettingsOptions",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(800, 0)
        };
        options.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(options);

        if (_optionTemplate?.TryGetTarget(out var template) == true && GodotObject.IsInstanceValid(template))
        {
            SsaSettingsUiState.EnableRandomCardsBox = SsaNativeSettingsPatch.AddToggleRow(
                options, template, SsaSettingsUiState.EnableRandomCardsLineName, "SSA_ENABLE_RANDOM");
            SsaSettingsUiState.FreeChaosBox = SsaNativeSettingsPatch.AddToggleRow(
                options, template, SsaSettingsUiState.FreeChaosLineName, "SSA_FREE_CHAOS");
            SsaSettingsUiState.RandomPortraitsBox = SsaNativeSettingsPatch.AddToggleRow(
                options, template, SsaSettingsUiState.RandomPortraitsLineName, "SSA_RANDOM_PORTRAITS");
            SsaSettingsUiState.RewriteVanillaBox = SsaNativeSettingsPatch.AddToggleRow(
                options, template, SsaSettingsUiState.RewriteVanillaLineName, "SSA_REWRITE_VANILLA");
            SsaSettingsUiState.ShowInternalIrTipBox = SsaNativeSettingsPatch.AddToggleRow(
                options, template, SsaSettingsUiState.ShowInternalIrTipLineName, "SSA_SHOW_IR_TIP");
            _initialFocus = SsaSettingsUiState.EnableRandomCardsBox;
            SyncBoxes();
        }

        var backButton = PreloadManager.Cache.GetScene(SceneHelper.GetScenePath("ui/back_button"))
            .Instantiate<NBackButton>();
        backButton.Name = "BackButton";
        AddChild(backButton);
        backButton.Enable();
        AccessTools.Field(typeof(NSubmenu), "_backButton")?.SetValue(this, backButton);
        ConnectSignals();
        backButton.Connect(NClickableControl.SignalName.Released,
            Callable.From<NButton>(_ => { if (GetParent() is NSubmenuStack s) s.Pop(); }));
    }

    protected override void OnSubmenuShown() => SyncBoxes();
    public override void OnSubmenuOpened() => SyncBoxes();

    private static void SyncBoxes()
    {
        if (GodotObject.IsInstanceValid(SsaSettingsUiState.EnableRandomCardsBox))
            SsaSettingsUiState.EnableRandomCardsBox!.IsTicked = SsaModSettings.EnableRandomCards;
        if (GodotObject.IsInstanceValid(SsaSettingsUiState.FreeChaosBox))
            SsaSettingsUiState.FreeChaosBox!.IsTicked = SsaModSettings.FreeChaos;
        if (GodotObject.IsInstanceValid(SsaSettingsUiState.RandomPortraitsBox))
            SsaSettingsUiState.RandomPortraitsBox!.IsTicked = SsaModSettings.RandomPortraits;
        if (GodotObject.IsInstanceValid(SsaSettingsUiState.RewriteVanillaBox))
            SsaSettingsUiState.RewriteVanillaBox!.IsTicked = SsaModSettings.RewriteVanillaCardDescriptions;
        if (GodotObject.IsInstanceValid(SsaSettingsUiState.ShowInternalIrTipBox))
            SsaSettingsUiState.ShowInternalIrTipBox!.IsTicked = SsaModSettings.ShowInternalIrHoverTip;
    }
}

[HarmonyPatch(typeof(NSettingsScreen), nameof(NSettingsScreen._Ready))]
internal static class SsaNativeSettingsPatch
{
    private static void Postfix(NSettingsScreen __instance)
    {
        // Retry late RitsuLib registration (when STS2-RitsuLib loads after StaticSingleAnthony).
        // Prefer RitsuLib's unified Mod Settings UI whenever RitsuLib is loaded.
        if (SsaRitsuLibSettingsBridge.TryRegister() || SsaRitsuLibSettingsBridge.IsRegistered)
            return;

        try
        {
            SsaSettingsUiState.EnsureUiLocalizationInstalled();
            var panel = __instance.GetNodeOrNull<NSettingsPanel>("%GeneralSettings");
            if (panel is null) return;
            var content = panel.Content;
            var toggleTemplate = content.GetNodeOrNull<Control>("FastMode");
            var buttonTemplate = content.GetNodeOrNull<Control>("Modding");
            if (toggleTemplate is null || buttonTemplate is null) return;

            SsaSettingsSubmenu.CaptureTemplate(toggleTemplate);

            var anchor = content.GetNodeOrNull<Node>("ModdingDivider");
            var insertIdx = anchor?.GetIndex() ?? content.GetChildCount();

            if (content.GetNodeOrNull<Control>(SsaSettingsUiState.GroupLineName) is null)
            {
                if (CanPushSubmenu(__instance))
                {
                    var line = (Control)buttonTemplate.Duplicate(6);
                    line.Name = SsaSettingsUiState.GroupLineName;
                    FixOwnerRecursive(line, line);
                    content.AddChild(line);
                    content.MoveChild(line, insertIdx);
                    line.Visible = true;
                    SetLabel(line.GetNodeOrNull<Node>("Label"), SsaSettingsUiState.Loc("SSA_SETTINGS_GROUP"));
                    var btn = line.GetNodeOrNull<NOpenModdingScreenButton>("ModdingButton");
                    if (btn is not null)
                    {
                        btn.Name = SsaSettingsUiState.GroupButtonName;
                        btn.Enable();
                        SetLabel(btn.GetNodeOrNull<Node>("Label"), SsaSettingsUiState.Loc("SSA_SETTINGS_OPEN"));
                        btn.Connect(NClickableControl.SignalName.Released,
                            Callable.From<NButton>(_ => OpenSubmenu(panel)));
                    }
                }
                else
                {
                    SsaSettingsUiState.EnableRandomCardsBox = AddToggleRow(content, toggleTemplate, SsaSettingsUiState.EnableRandomCardsLineName, "SSA_ENABLE_RANDOM", insertIdx);
                    SsaSettingsUiState.FreeChaosBox = AddToggleRow(content, toggleTemplate, SsaSettingsUiState.FreeChaosLineName, "SSA_FREE_CHAOS", insertIdx + 1);
                    SsaSettingsUiState.RandomPortraitsBox = AddToggleRow(content, toggleTemplate, SsaSettingsUiState.RandomPortraitsLineName, "SSA_RANDOM_PORTRAITS", insertIdx + 2);
                    SsaSettingsUiState.RewriteVanillaBox = AddToggleRow(content, toggleTemplate, SsaSettingsUiState.RewriteVanillaLineName, "SSA_REWRITE_VANILLA", insertIdx + 3);
                }
                panel.Call(NSettingsPanel.MethodName.RefreshSize);
                panel.Call(NSettingsPanel.MethodName.UpdateNavigation);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[StaticSingleAnthony] Native settings fallback injection skipped: {ex.Message}");
        }
    }

    internal static NFastModeTickbox? AddToggleRow(Node parent, Control template, string lineName, string labelKey, int? moveIndex = null)
    {
        var line = (Control)template.Duplicate(6);
        line.Name = lineName;
        FixOwnerRecursive(line, line);
        SetLabel(line.GetNodeOrNull<Node>("Label"), SsaSettingsUiState.Loc(labelKey));
        parent.AddChild(line);
        if (moveIndex is { } idx)
            parent.MoveChild(line, idx);
        var box = FindToggle(line);
        if (box is not null)
        {
            var kind = SsaSettingsUiState.ResolveKind(box);
            box.IsTicked = SsaSettingsUiState.GetValue(kind);
        }
        return box;
    }

    private static bool CanPushSubmenu(Node node)
    {
        for (Node? cur = node; cur is not null; cur = cur.GetParent())
            if (cur is NSubmenuStack) return true;
        return false;
    }

    private static void OpenSubmenu(Node node)
    {
        for (Node? cur = node; cur is not null; cur = cur.GetParent())
        {
            if (cur is NSubmenuStack stack)
            {
                var submenu = stack.GetChildren().OfType<SsaSettingsSubmenu>().FirstOrDefault();
                if (submenu is null)
                {
                    submenu = new SsaSettingsSubmenu { Name = "SsaSettingsSubmenu" };
                    stack.AddChild(submenu);
                }
                AccessTools.Field(typeof(NSubmenu), "_stack")?.SetValue(submenu, stack);
                stack.Push(submenu);
                return;
            }
        }
    }

    private static NFastModeTickbox? FindToggle(Node root)
    {
        if (root is NFastModeTickbox t) return t;
        foreach (var ch in root.GetChildren())
            if (FindToggle(ch) is { } found) return found;
        return null;
    }

    private static void FixOwnerRecursive(Node root, Node owner)
    {
        foreach (var ch in root.GetChildren())
        {
            ch.Owner = owner;
            FixOwnerRecursive(ch, owner);
        }
    }

    private static void SetLabel(Node? node, string text)
    {
        switch (node)
        {
            case MegaRichTextLabel rich: rich.Text = text; break;
            case MegaLabel mega: mega.SetTextAutoSize(text); break;
            case RichTextLabel rt: rt.Text = text; break;
            case Label lbl: lbl.Text = text; break;
        }
    }
}

[HarmonyPatch(typeof(NFastModeTickbox), nameof(NFastModeTickbox.SetFromSettings))]
internal static class SsaTickboxSetPatch
{
    private static bool Prefix(NFastModeTickbox __instance)
    {
        var kind = SsaSettingsUiState.ResolveKind(__instance);
        if (kind == SsaSettingsUiState.OptionKind.None) return true;
        __instance.IsTicked = SsaSettingsUiState.GetValue(kind);
        return false;
    }
}

[HarmonyPatch(typeof(NFastModeTickbox), "OnTick")]
internal static class SsaTickboxOnPatch
{
    private static bool Prefix(NFastModeTickbox __instance)
    {
        var kind = SsaSettingsUiState.ResolveKind(__instance);
        if (kind == SsaSettingsUiState.OptionKind.None) return true;
        SsaSettingsUiState.SetValue(kind, true);
        __instance.IsTicked = SsaSettingsUiState.GetValue(kind);
        SsaSettingsUiState.EnsureUiLocalizationInstalled();
        SsaSettingsUiState.FindSettingsScreen(__instance)?.ShowToast(
            new LocString("main_menu_ui", SsaSettingsUiState.ToastKey(kind, true)));
        return false;
    }
}

[HarmonyPatch(typeof(NFastModeTickbox), "OnUntick")]
internal static class SsaTickboxOffPatch
{
    private static bool Prefix(NFastModeTickbox __instance)
    {
        var kind = SsaSettingsUiState.ResolveKind(__instance);
        if (kind == SsaSettingsUiState.OptionKind.None) return true;
        SsaSettingsUiState.SetValue(kind, false);
        __instance.IsTicked = SsaSettingsUiState.GetValue(kind);
        SsaSettingsUiState.EnsureUiLocalizationInstalled();
        SsaSettingsUiState.FindSettingsScreen(__instance)?.ShowToast(
            new LocString("main_menu_ui", SsaSettingsUiState.ToastKey(kind, false)));
        return false;
    }
}

[HarmonyPatch(typeof(NFastModeHoverTip), "OnHovered")]
internal static class SsaHoverTipPatch
{
    private static bool Prefix(NFastModeHoverTip __instance)
    {
        var (titleKey, descKey) = __instance.Name.ToString() switch
        {
            SsaSettingsUiState.EnableRandomCardsLineName => ("SSA_ENABLE_RANDOM", "SSA_ENABLE_RANDOM_DESC"),
            SsaSettingsUiState.FreeChaosLineName => ("SSA_FREE_CHAOS", "SSA_FREE_CHAOS_DESC"),
            SsaSettingsUiState.RandomPortraitsLineName => ("SSA_RANDOM_PORTRAITS", "SSA_RANDOM_PORTRAITS_DESC"),
            SsaSettingsUiState.RewriteVanillaLineName => ("SSA_REWRITE_VANILLA", "SSA_REWRITE_VANILLA_DESC"),
            SsaSettingsUiState.ShowInternalIrTipLineName => ("SSA_SHOW_IR_TIP", "SSA_SHOW_IR_TIP_DESC"),
            _ => (null, null)
        };
        if (titleKey is null || descKey is null) return true;
        SsaSettingsUiState.EnsureUiLocalizationInstalled();
        var tip = new HoverTip(new LocString("main_menu_ui", titleKey), new LocString("main_menu_ui", descKey));
        var offset = AccessTools.Field(typeof(NSettingsScreen), "_settingTipsOffset")?.GetValue(null) is Vector2 v
            ? v
            : new Vector2(360f, 0f);
        for (Node? cur = __instance; cur is not null; cur = cur.GetParent())
        {
            if (cur is SsaSettingsSubmenu)
            {
                offset += new Vector2(72f, 0f);
                break;
            }
        }
        NHoverTipSet.CreateAndShow(__instance, tip)?.SetGlobalPosition(__instance.GlobalPosition + offset);
        return false;
    }
}
