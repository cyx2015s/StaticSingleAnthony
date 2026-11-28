using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using StaticSingleAnthony.Core;

namespace StaticSingleAnthony.Mod;

internal static class SsaModSettings
{
    private sealed class SettingsData
    {
        public int Schema { get; set; } = 2;
        public bool EnableRandomCards { get; set; } = true;
        public bool FreeChaos { get; set; }
        public bool RewriteVanillaCardDescriptions { get; set; }
        public bool RandomPortraits { get; set; }
        public bool ShowInternalIrHoverTip { get; set; }
    }

    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static bool _loaded;
    private static bool _enableRandomCards = true;
    private static bool _freeChaos;
    private static bool _rewriteVanillaCardDescriptions;
    private static bool _randomPortraits;
    private static bool _showInternalIrHoverTip;

    private static string SettingsPath
    {
        get
        {
            try
            {
                return Path.Combine(OS.GetUserDataDir(), "StaticSingleAnthony", "settings.json");
            }
            catch
            {
                return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "SlayTheSpire2", "StaticSingleAnthony", "settings.json");
            }
        }
    }

    internal static bool EnableRandomCards
    {
        get { EnsureLoaded(); return _enableRandomCards; }
        set
        {
            EnsureLoaded();
            lock (Sync)
            {
                if (_enableRandomCards == value) return;
                _enableRandomCards = value;
                SaveLocked();
            }
            Log.Info($"[StaticSingleAnthony] EnableRandomCards {(value ? "enabled" : "disabled")} (applies out of run & on next run).");
        }
    }

    internal static SynthesisFreedomMode FreedomMode =>
        FreeChaos ? SynthesisFreedomMode.FreeChaos : SynthesisFreedomMode.VanillaCurated;

    internal static bool FreeChaos
    {
        get { EnsureLoaded(); return _freeChaos; }
        set
        {
            EnsureLoaded();
            lock (Sync)
            {
                if (_freeChaos == value) return;
                _freeChaos = value;
                SsaRunManager.FreedomMode = FreedomMode;
                SaveLocked();
            }
            Log.Info($"[StaticSingleAnthony] FreeChaos {(value ? "enabled" : "disabled")} (applies on next run).");
        }
    }

    internal static bool RewriteVanillaCardDescriptions
    {
        get { EnsureLoaded(); return _rewriteVanillaCardDescriptions; }
        set
        {
            EnsureLoaded();
            lock (Sync)
            {
                if (_rewriteVanillaCardDescriptions == value) return;
                _rewriteVanillaCardDescriptions = value;
                SaveLocked();
            }
            Log.Info($"[StaticSingleAnthony] RewriteVanillaCardDescriptions {(value ? "enabled" : "disabled")}.");
        }
    }

    internal static bool RandomPortraits
    {
        get { EnsureLoaded(); return _randomPortraits; }
        set
        {
            EnsureLoaded();
            lock (Sync)
            {
                if (_randomPortraits == value) return;
                _randomPortraits = value;
                SaveLocked();
            }
            Log.Info($"[StaticSingleAnthony] RandomPortraits {(value ? "enabled" : "disabled")} (applies on next run).");
        }
    }

    internal static bool ShowInternalIrHoverTip
    {
        get { EnsureLoaded(); return _showInternalIrHoverTip; }
        set
        {
            EnsureLoaded();
            lock (Sync)
            {
                if (_showInternalIrHoverTip == value) return;
                _showInternalIrHoverTip = value;
                SaveLocked();
            }
            Log.Info($"[StaticSingleAnthony] ShowInternalIrHoverTip {(value ? "enabled" : "disabled")}.");
        }
    }

    internal static void EnsureLoaded()
    {
        lock (Sync)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var path = SettingsPath;
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var data = JsonSerializer.Deserialize<SettingsData>(json, JsonOptions);
                    if (data is not null)
                    {
                        _enableRandomCards = data.Schema >= 2 ? data.EnableRandomCards : true;
                        _freeChaos = data.FreeChaos;
                        _rewriteVanillaCardDescriptions = data.RewriteVanillaCardDescriptions;
                        _randomPortraits = data.RandomPortraits;
                        _showInternalIrHoverTip = data.ShowInternalIrHoverTip;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[StaticSingleAnthony] Failed to load settings.json: {ex.Message}");
            }
            SsaRunManager.FreedomMode = _freeChaos ? SynthesisFreedomMode.FreeChaos : SynthesisFreedomMode.VanillaCurated;
        }
    }

    internal static void Save()
    {
        EnsureLoaded();
        lock (Sync)
            SaveLocked();
    }

    private static void SaveLocked()
    {
        try
        {
            var path = SettingsPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var data = new SettingsData
            {
                Schema = 2,
                EnableRandomCards = _enableRandomCards,
                FreeChaos = _freeChaos,
                RewriteVanillaCardDescriptions = _rewriteVanillaCardDescriptions,
                RandomPortraits = _randomPortraits,
                ShowInternalIrHoverTip = _showInternalIrHoverTip
            };
            File.WriteAllText(path, JsonSerializer.Serialize(data, JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Warn($"[StaticSingleAnthony] Failed to save settings.json: {ex.Message}");
        }
    }
}
