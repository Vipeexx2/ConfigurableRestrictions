using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Bsg.GameSettings;
using EFT.Settings.Game;
using EFT.UI;
using EFT.UI.Settings;
using HarmonyLib;
using UnityEngine;

namespace RestrictionRemover.Client;

/// <summary>Widens the field of view slider in the game's own settings.</summary>
internal static class FieldOfView
{
    // What the game allows.
    private const int GameMin = 50;
    private const int GameMax = 75;
    // Aiming takes 15 off, and from about 160 the picture is stretched beyond use.
    private const int Min = 20;
    private const int Max = 150;
    // Marks a mod that was found while the option was already off.
    private const char AlreadyOff = '-';

    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static bool _patched;

    public static void Start(ManualLogSource log, ConfigEntry<bool> enabled)
    {
        _log = log;
        _enabled = enabled;
        _enabled.SettingChanged += (_, _) => Patch();
        Patch();
    }

    // Another field of view mod does the same job, so this option turns itself off when one is installed.
    // Only once per mod: whoever turns it on again afterwards keeps it. If this turned it off, it comes back on when that mod is gone.
    public static void MakeRoomFor(IEnumerable<BepInPlugin> plugins, ConfigFile config)
    {
        try
        {
            var other = plugins.FirstOrDefault(plugin => plugin != null && plugin.GUID != Plugin.Guid && (IsFieldOfView(plugin.GUID) || IsFieldOfView(plugin.Name)));
            var hidden = new ConfigDescription("Used by the mod itself. The field of view mod that this mod made room for.", null, new ConfigurationManagerAttributes());
            var madeRoomFor = config.Bind("Internal", "Other field of view mod", "", hidden);
            var before = madeRoomFor.Value;
            if (before.TrimStart(AlreadyOff) == (other?.GUID ?? ""))
            {
                return;
            }

            var wasOn = _enabled.Value;
            madeRoomFor.Value = other == null ? "" : wasOn ? other.GUID : AlreadyOff + other.GUID;
            if (other != null && wasOn)
            {
                _enabled.Value = false;
                _log?.LogInfo("Field of view: turned off, because " + other.Name + " is installed. You can turn it on again in the F12 menu.");
            }
            else if (other == null && before[0] != AlreadyOff && !wasOn)
            {
                _enabled.Value = true;
                _log?.LogInfo("Field of view: the other mod is gone, so the option is on again.");
            }
        }
        catch (Exception e)
        {
            _log?.LogWarning("Field of view: " + e);
        }
    }

    private static bool IsFieldOfView(string name) =>
        name != null && Regex.IsMatch(name, "fov|field[ ._-]?of[ ._-]?view", RegexOptions.IgnoreCase);

    // Only hooks into the game once the option is on.
    private static void Patch()
    {
        if (_patched || !_enabled.Value)
        {
            return;
        }

        _patched = true;
        try
        {
            var harmony = new Harmony("com.vipe-exx2.restrictionremover.fov");
            // The nameless function that keeps the setting between 50 and 75. It is the first one the settings define.
#if SPT5
            const string clamp = "__ctor_b__41_0";
            var slider = AccessTools.Method(typeof(SettingFloatSlider), nameof(SettingFloatSlider.BindTo), new[] { typeof(GameSetting<int>), typeof(int), typeof(int) });
#else
            const string clamp = "method_0";
            var slider = AccessTools.Method(typeof(SettingsTab), nameof(SettingsTab.BindNumberSliderToSetting), new[] { typeof(NumberSlider), typeof(GameSetting<int>), typeof(float), typeof(float) });
#endif
            var limit = typeof(GameSettingsGroup).GetNestedTypes(AccessTools.all)
                .Select(type => type.GetMethod(clamp, AccessTools.all, null, new[] { typeof(int) }, null))
                .FirstOrDefault(method => method != null && method.ReturnType == typeof(int));
            if (limit == null || slider == null)
            {
                throw new MissingMethodException("The game's field of view setting was not found.");
            }

            harmony.Patch(limit, postfix: new HarmonyMethod(typeof(FieldOfView), nameof(AfterClamp)));
            harmony.Patch(slider, new HarmonyMethod(typeof(FieldOfView), nameof(BeforeSlider)));
        }
        catch (Exception e)
        {
            _log?.LogWarning("Field of view: " + e);
        }
    }

    private static void AfterClamp(int __0, ref int __result)
    {
        // Leaves the number alone if this turns out to be the limit of some other setting.
        if (_enabled.Value && __result == Mathf.Clamp(__0, GameMin, GameMax))
        {
            __result = Mathf.Clamp(__0, Min, Max);
        }
    }

#if SPT5
    private static void BeforeSlider(ref int __1, ref int __2)
#else
    private static void BeforeSlider(ref float __2, ref float __3)
#endif
    {
#if SPT5
        ref var min = ref __1;
        ref var max = ref __2;
#else
        ref var min = ref __2;
        ref var max = ref __3;
#endif
        // No other slider goes from 50 to 75.
        if (_enabled.Value && min == GameMin && max == GameMax)
        {
            min = Min;
            max = Max;
        }
    }
}

/// <summary>The F12 menu looks for a class with this name. This one hides a setting.</summary>
internal sealed class ConfigurationManagerAttributes
{
    public bool? Browsable = false;
}
