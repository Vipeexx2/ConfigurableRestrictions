using System;
using System.Linq;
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
            var harmony = new Harmony("com.vipeexx2.restrictionremover.fov");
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
