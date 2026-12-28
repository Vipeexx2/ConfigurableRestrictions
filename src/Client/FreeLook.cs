using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace RestrictionRemover.Client;

/// <summary>Lets you look in every direction with free look. Bots keep the normal limits.</summary>
internal static class FreeLook
{
    // Far beyond any angle, because the game also uses this number to reduce how far down you can look.
    private const float NoLimit = 1000000f;
    // Just short of straight up and down, so the view never flips upside down.
    private const float MaxPitch = 89f;

#if !SPT5
    private static readonly AccessTools.FieldRef<Player, float> Yaw = AccessTools.FieldRefAccess<Player, float>("_horizontal");
    private static readonly AccessTools.FieldRef<Player, float> Pitch = AccessTools.FieldRefAccess<Player, float>("_vertical");
    private static readonly AccessTools.FieldRef<Player, bool> Looking = AccessTools.FieldRefAccess<Player, bool>("_mouseLookControl");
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
            new Harmony("com.vipe-exx2.restrictionremover.freelook").Patch(
                AccessTools.Method(typeof(Player), nameof(Player.Look), new[] { typeof(float), typeof(float), typeof(bool) }),
                new HarmonyMethod(typeof(FreeLook), nameof(BeforeLook)), new HarmonyMethod(typeof(FreeLook), nameof(AfterLook)));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // The limits are shared by every character, so they are only lifted while the game works out where you look.
    private static void BeforeLook(Player __instance, float __0, float __1, ref Limits __state)
    {
        try
        {
            if (!_enabled.Value || __instance.IsAI)
            {
                return;
            }

            var settings = EFTHardSettings.Instance;
            var before = new Limits { Changed = true, Horizontal = settings.MOUSE_LOOK_HORIZONTAL_LIMIT, Vertical = settings.MOUSE_LOOK_VERTICAL_LIMIT };

            // Turning past your back continues on the other side, so letting go always takes the short way back.
#if SPT5
            var yaw = __instance._horizontal = Wrap(__instance._horizontal);
#else
            ref var yaw = ref Yaw(__instance);
            yaw = Wrap(yaw);
#endif
            var limits = VerticalLimits(__instance.Rotation.y, yaw - __0);

            // While sprinting the game stops the head from going down as soon as the view points well below the horizon,
            // which throws the view back up.
            if (__instance.IsSprintEnabled)
            {
                before.Pitch = Mathf.Clamp(GetPitch(__instance) + __1, limits.x, limits.y);
                before.CutOff = before.Pitch > 0.01f;
            }

            __state = before;
            settings.MOUSE_LOOK_HORIZONTAL_LIMIT = new Vector2(-NoLimit, NoLimit);
            settings.MOUSE_LOOK_VERTICAL_LIMIT = limits;
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void AfterLook(Player __instance, bool __2, Limits __state)
    {
        if (!__state.Changed)
        {
            return;
        }

        try
        {
            var settings = EFTHardSettings.Instance;
            settings.MOUSE_LOOK_HORIZONTAL_LIMIT = __state.Horizontal;
            settings.MOUSE_LOOK_VERTICAL_LIMIT = __state.Vertical;
            if (__state.CutOff)
            {
                // Once free look is let go, the view glides back like it does otherwise.
                var pitch = IsLooking(__instance) || !__2 ? __state.Pitch : Mathf.Lerp(__state.Pitch, 0f, Time.deltaTime * 15f);
                SetPitch(__instance, pitch);
                __instance.HeadRotation = new Vector3(pitch, __instance.HeadRotation.y, 0f);
                __instance.ProceduralWeaponAnimation.SetHeadRotation(__instance.HeadRotation);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

#if SPT5
    private static float GetPitch(Player player) => player._vertical;

    private static void SetPitch(Player player, float value) => player._vertical = value;

    private static bool IsLooking(Player player) => player._mouseLookControl;
#else
    private static float GetPitch(Player player) => Pitch(player);

    private static void SetPitch(Player player, float value) => Pitch(player) = value;

    private static bool IsLooking(Player player) => Looking(player);
#endif

    private static float Wrap(float angle) => Mathf.Repeat(angle + 180f, 360f) - 180f;

    // How far the head can go up and down before the view tips past straight up or straight down.
    internal static Vector2 VerticalLimits(float bodyPitch, float yaw)
    {
        var body = bodyPitch * Mathf.Deg2Rad;
        var tilt = Mathf.Atan2(Mathf.Sin(body) * Mathf.Cos(yaw * Mathf.Deg2Rad), Mathf.Cos(body)) * Mathf.Rad2Deg;
        return new Vector2(Mathf.Min(-MaxPitch - tilt, 0f), Mathf.Max(MaxPitch - tilt, 0f));
    }

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Free look: " + e);
        }
    }

    internal struct Limits
    {
        public bool Changed;
        public Vector2 Horizontal;
        public Vector2 Vertical;

        /// <summary>Where the head points up or down, for when the game cuts it off.</summary>
        public float Pitch;
        public bool CutOff;
    }
}
