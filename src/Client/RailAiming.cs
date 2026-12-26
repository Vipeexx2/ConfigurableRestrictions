using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.Animations;
using HarmonyLib;
using UnityEngine;

namespace RestrictionRemover.Client;

/// <summary>
/// Lets you aim through a scope on the side or underneath of a weapon. The game already turns the weapon to line up a tilted sight,
/// but it ignores sights that are tilted more than 55 degrees.
/// </summary>
internal static class RailAiming
{
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static bool _patched;
    private static bool _reported;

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
            var target = AccessTools.DeclaredMethod(typeof(ProceduralWeaponAnimation), "ScopeRotationWithinLimits", new[] { typeof(Transform) })
                ?? throw new MissingMethodException(nameof(ProceduralWeaponAnimation), "ScopeRotationWithinLimits");
            new Harmony("com.vipe-exx2.restrictionremover.railaiming").Patch(target, postfix: new HarmonyMethod(typeof(RailAiming), nameof(AfterWithinLimits)));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterWithinLimits(Transform __0, ref bool __result)
    {
        if (__result || !_enabled.Value)
        {
            return;
        }

        try
        {
            __result = IsScope(__0);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // Iron sights keep the limit: the game also uses it to skip the ones that are folded away.
    private static bool IsScope(Transform aimPoint)
    {
        for (var part = aimPoint; part != null; part = part.parent)
        {
            if (part.GetComponent<ScopePrefabCache>() != null)
            {
                return true;
            }
        }

        return false;
    }

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Aiming through scopes on side rails: " + e);
        }
    }
}
