using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.NextObservedPlayer;
using HarmonyLib;
using UnityEngine;

namespace RestrictionRemover.Client;

/// <summary>
/// The left hand always holds a foregrip if there is one. With a grip on top or on the right side of a weapon, that puts the arm
/// straight through the weapon or its magazine, so the hand holds the weapon as if that grip wasn't there.
/// On a grip on the left side the arm would come from above, over the weapon, so the hand turns around the grip until the arm comes from below.
/// </summary>
internal static class GripHold
{
    // How far a grip may point up, right or along the barrel, as part of its length. The arm only fits straight down and to the left.
    private const float Reach = 0.35f;

    // How far below straight back the arm comes from on a grip on the left side, in degrees.
    private const float ArmAngle = 45f;

    private static readonly List<GameObject> Hidden = new List<GameObject>();
    private static readonly Dictionary<int, Turn> Turned = new Dictionary<int, Turn>();
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _rails;
    private static ConfigEntry<bool> _fixClipping;
    private static bool _patched;
    private static bool _reported;

    public static void Start(ManualLogSource log, ConfigEntry<bool> rails, ConfigEntry<bool> fixClipping)
    {
        _log = log;
        _rails = rails;
        _fixClipping = fixClipping;
        _rails.SettingChanged += (_, _) => Patch();
        _fixClipping.SettingChanged += (_, _) => Patch();
        Patch();
    }

    private static bool IsOn => _rails.Value && _fixClipping.Value;

    // Only hooks into the game once both options are on.
    private static void Patch()
    {
        if (_patched || !IsOn)
        {
            return;
        }

        _patched = true;
        var harmony = new Harmony("com.vipe-exx2.restrictionremover.griphold");
        // These pick what the hands hold: for yourself, for everyone else in a raid, and for the character in the menus.
        Hook(harmony, typeof(Player), nameof(Player.UpdateFirstPersonGrip), nameof(BeforePlayer));
        Hook(harmony, typeof(BundleAnimationBones), nameof(BundleAnimationBones.UpdatePersonGrip), nameof(BeforeObserved));
        Hook(harmony, typeof(MenuPlayerPoser), nameof(MenuPlayerPoser.UpdatePersonGrip), nameof(BeforeMenu));
    }

    private static void Hook(Harmony harmony, Type type, string name, string prefix)
    {
        try
        {
            var target = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.Name, name);
            harmony.Patch(target, new HarmonyMethod(typeof(GripHold), prefix), new HarmonyMethod(typeof(GripHold), nameof(After)));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void BeforePlayer(Player __instance) => Hide(() => __instance.PlayerBones.WeaponRoot.Original);

    private static void BeforeObserved(BundleAnimationBones __instance) => Hide(() => __instance._bodyBones.WeaponRoot.Original);

    private static void BeforeMenu(TransformLinks __0) => Hide(() => __0 == null ? null : __0.Self);

    // The game skips holds that are switched off, so they are off just while it picks one.
    private static void Hide(Func<Transform> weapon)
    {
        try
        {
            ShowAgain();
            if (!IsOn)
            {
                TurnAllBack();
                return;
            }

            var root = weapon();
            if (root == null)
            {
                return;
            }

            foreach (var hold in root.GetComponentsInChildren<GripPose>())
            {
                if (hold.Hand != GripPose.EHand.Left)
                {
                    continue;
                }

                // Parts are used again on other weapons and rails, so every hold starts from how the game made it.
                TurnBack(hold.transform);
                if (!TryGetRail(hold.transform, out var grip, out var weaponBone))
                {
                    continue;
                }

                // Parts stick out along their Y axis. For every weapon, X is right, Z is up and Y runs from the muzzle to the stock.
                var points = weaponBone.InverseTransformDirection(grip.up);
                if (points.x > Reach || points.z > Reach || Math.Abs(points.y) > Reach)
                {
                    Hidden.Add(hold.gameObject);
                }
                else if (points.x < -0.8f)
                {
                    TurnAround(hold.transform, grip, weaponBone);
                }
            }

            foreach (var hold in Hidden)
            {
                hold.SetActive(false);
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void After()
    {
        try
        {
            ShowAgain();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    private static void ShowAgain()
    {
        foreach (var hold in Hidden)
        {
            if (hold != null)
            {
                hold.SetActive(true);
            }
        }

        Hidden.Clear();
    }

    private static void TurnAround(Transform hold, Transform grip, Transform weaponBone)
    {
        // On the hand, Z runs along the knuckles and X from the fingers to the wrist. Angled grips aren't round, so the hand only fits one way.
        var axis = grip.up;
        if (Math.Abs(Vector3.Dot(hold.forward, axis)) < 0.905f)
        {
            return;
        }

        const float angle = ArmAngle * Mathf.Deg2Rad;
        var arm = Flatten(hold.right, axis);
        var wanted = Flatten(weaponBone.TransformDirection(new Vector3(0f, Mathf.Cos(angle), -Mathf.Sin(angle))), axis);
        var turn = Mathf.Atan2(Vector3.Dot(Vector3.Cross(arm, wanted), axis), Vector3.Dot(arm, wanted)) * Mathf.Rad2Deg;
        Turned[hold.GetInstanceID()] = new Turn { Hold = hold, Position = hold.localPosition, Rotation = hold.localRotation };
        hold.RotateAround(grip.position, axis, turn);
    }

    private static Vector3 Flatten(Vector3 direction, Vector3 axis) => direction - axis * Vector3.Dot(direction, axis);

    private static void TurnBack(Transform hold)
    {
        var id = hold.GetInstanceID();
        if (Turned.TryGetValue(id, out var turn))
        {
            Turned.Remove(id);
            hold.localPosition = turn.Position;
            hold.localRotation = turn.Rotation;
        }
    }

    private static void TurnAllBack()
    {
        foreach (var turn in Turned.Values)
        {
            if (turn.Hold != null)
            {
                turn.Hold.localPosition = turn.Position;
                turn.Hold.localRotation = turn.Rotation;
            }
        }

        Turned.Clear();
    }

    private static bool TryGetRail(Transform hold, out Transform grip, out Transform weaponBone)
    {
        weaponBone = null;
        // The grip itself hangs directly on the bone of its slot.
        grip = hold;
        while (grip.parent != null && !grip.parent.name.StartsWith("mod_", StringComparison.OrdinalIgnoreCase))
        {
            grip = grip.parent;
        }

        // The game itself never puts a grip on a scope or laser rail. Its own grips are left alone.
        var slot = grip.parent == null ? "" : grip.parent.name;
        if (!slot.StartsWith("mod_tactical", StringComparison.OrdinalIgnoreCase) && !slot.StartsWith("mod_scope", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (var bone = grip.parent; bone != null; bone = bone.parent)
        {
            if (bone.name == "weapon" || bone.name == "Weapon_root")
            {
                weaponBone = bone;
                return true;
            }
        }

        return false;
    }

    private struct Turn
    {
        public Transform Hold;
        public Vector3 Position;
        public Quaternion Rotation;
    }

    private static void Report(Exception e)
    {
        if (!_reported)
        {
            _reported = true;
            _log?.LogWarning("Holding weapons with a grip on the side: " + e);
        }
    }
}
