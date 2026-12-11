using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace StaticSingleAnthony.Mod;

[ModInitializer(nameof(Init))]
public static class SsaModBootstrap
{
    private static bool _initialized;

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;

        SsaModSettings.EnsureLoaded();
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.CrueltyPower>("cruelty");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.TrackingPower>("tracking");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.UnmovablePower>("unmovable");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.FastenPower>("fasten");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.BiasedCognitionPower>("biased_cognition");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.WraithFormPower>("wraith_form");
        SsaCharacterModApi.RegisterPower<MegaCrit.Sts2.Core.Models.Powers.TheSealedThronePower>("the_sealed_throne");
        SsaRunManager.InitializeDefaults();
        SsaRitsuLibSettingsBridge.TryRegister();

        var harmony = new Harmony("staticsingleanthony.v01");
        var applied = 0;
        foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
            try
            {
                new PatchClassProcessor(harmony, type).Patch();
                applied++;
            }
            catch (Exception ex)
            {
                Log.Error($"[StaticSingleAnthony] Harmony patch failed for {type.FullName}: {ex}");
            }
        }

        SsaPoolPatches.InstallDynamicCharacterPatches(harmony);

        Log.Info($"[StaticSingleAnthony] Initialized SSA multi-character host ({SsaCardRegistry.TotalBuiltInSlots} built-in slots, {SsaRunManager.AllHosts.Count} pools, {applied} Harmony patch classes).");
    }
}
