using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace RestrictionRemover;

/// <summary>
/// How long your character takes to start, stop, turn and lean.
/// In most of these pairs X counts when you carry nothing and Y when you are fully loaded.
/// </summary>
internal sealed class InertiaRules(GlobalTable globals)
{
    private readonly Changes _changes = new();
    private bool _removed;

    public void Apply(ModConfig config)
    {
        if (config.RemoveInertiaRestrictions == _removed)
        {
            return;
        }

        _removed = config.RemoveInertiaRestrictions;
        if (_removed)
        {
            Remove(globals.Configuration.Inertia);
        }
        else
        {
            _changes.Undo();
        }
    }

    // The weight limits of inertia are set in WeightAndTraders, because the weight option needs them too.
    private void Remove(Inertia i)
    {
        // Walking: full speed and a full stop at once, also when you change direction.
        Both(i.WalkInertia, i.WalkInertia.X, value => i.WalkInertia = value);
        Both(i.MoveTimeRange, 0, value => i.MoveTimeRange = value);
        Both(i.SideTime, 1, value => i.SideTime = value);
        Both(i.DiagonalTime, 1, value => i.DiagonalTime = value);
        Both(i.MaxTimeWithoutInput, 0.03f, value => i.MaxTimeWithoutInput = value);
        _changes.Set(i.MinDirectionBlendTime, 0.02, value => i.MinDirectionBlendTime = value);

        // Sprinting: no slow start, no sliding on, and no slowing down in turns.
        Both(i.PreSprintAccelerationLimits, 10, value => i.PreSprintAccelerationLimits = value);
        Both(i.SprintBrakeInertia, 0, value => i.SprintBrakeInertia = value);
        Both(i.SprintTransitionMotionPreservation, 0, value => i.SprintTransitionMotionPreservation = value);
        FullSpeedAt(i.SprintSpeedInertiaCurveMin, value => i.SprintSpeedInertiaCurveMin = value);
        FullSpeedAt(i.SprintSpeedInertiaCurveMax, value => i.SprintSpeedInertiaCurveMax = value);

        // Leaning and stepping out: full speed at once, there and back.
        FullSpeedAt(i.InertiaTiltCurveMin, value => i.InertiaTiltCurveMin = value);
        FullSpeedAt(i.InertiaTiltCurveMax, value => i.InertiaTiltCurveMax = value);
        Both(i.TiltInertiaMaxSpeed, 1, value => i.TiltInertiaMaxSpeed = value);
        Both(i.InertiaBackwardCoef, 1, value => i.InertiaBackwardCoef = value);
        var stepOut = Math.Max(i.TiltMaxSideBackSpeed.X, i.TiltStartSideBackSpeed.X);
        Both(i.TiltMaxSideBackSpeed, stepOut, value => i.TiltMaxSideBackSpeed = value);
        Both(i.TiltStartSideBackSpeed, stepOut, value => i.TiltStartSideBackSpeed = value);

        // Landing after a jump no longer slows you down. Falling from too high still does.
        _changes.Set(i.BaseJumpPenalty, 0, value => i.BaseJumpPenalty = value);
        Both(i.SpeedInertiaAfterJump, 1, value => i.SpeedInertiaAfterJump = value);

        Both(i.WeaponFlipSpeed, i.WeaponFlipSpeed.X, value => i.WeaponFlipSpeed = value);
    }

    private void Both(Vector3 before, float after, Action<Vector3> set) => _changes.Set(before, new Vector3(after, after, before.Z), set);

    // These are points on a curve: X is the place, Y the speed there.
    private void FullSpeedAt(Vector3 before, Action<Vector3> set) => _changes.Set(before, new Vector3(before.X, 1, before.Z), set);
}
