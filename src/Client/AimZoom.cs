using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.Settings;
using HarmonyLib;

namespace RestrictionRemover.Client;

/// <summary>Keeps your normal field of view while you aim. A scope still magnifies what you see through its lens.</summary>
internal static class AimZoom
{
#if SPT5
    // The game picks one of these when it starts.
    private static readonly Type[] Cameras = { typeof(CameraManagerRs), typeof(CameraManagerMono) };
#else
    private static readonly Type[] Cameras = { typeof(CameraManager) };
#endif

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
            var harmony = new Harmony("com.vipe-exx2.restrictionremover.aimzoom");
            foreach (var type in Cameras)
            {
                var target = AccessTools.DeclaredMethod(type, "SetFov", new[] { typeof(float), typeof(float), typeof(bool) })
                    ?? throw new MissingMethodException(type.Name, "SetFov");
                harmony.Patch(target, new HarmonyMethod(typeof(AimZoom), nameof(BeforeSetFov)));
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // The game calls this once when you start or stop aiming, not every frame.
    private static void BeforeSetFov(ref float __0, bool __2)
    {
        if (!_enabled.Value)
        {
            return;
        }

        try
        {
            // The last value is only false while aiming. Letting go of free look while aiming zooms in too, but passes true.
            if (!__2 || GamePlayerOwner.MyPlayer?.ProceduralWeaponAnimation?.IsAiming == true)
            {
                __0 = Singleton<SettingsManager>.Instance.Game.Settings.FieldOfView.Value;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Zoom when aiming: " + e);
        }
    }
}
