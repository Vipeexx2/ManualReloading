using System.Reflection;
using AnimationSystem;
using HarmonyLib;
using UnityEngine;

namespace ManualReloading;

/// <summary>Brings a weapon animator to a stop within a few frames and puts its speed back afterwards.</summary>
internal sealed class AnimatorHold(IAnimator animator)
{
    private const float BrakeSeconds = 0.05f;

    /// <summary>The one gun that stands still right now.</summary>
    private static AnimatorHold? _active;
    private static bool _writing;

    private readonly IntPtr _pointer = (animator as Il2CppObjectBase)?.Pointer ?? IntPtr.Zero;
    private float _speed;
    private float _factor = 1f;

    /// <summary>
    /// The game or another mod sets the speed of an animator. During a pause that would let the reload creep on, so it
    /// only becomes the speed to go on with after the pause.
    /// </summary>
    public static float Filter(IntPtr pointer, float speed)
    {
        if (_active == null || _writing || speed <= 0f || _active._pointer != pointer)
        {
            return speed;
        }

        _active._speed = speed;
        return speed * _active._factor;
    }

    /// <summary>
    /// Braking now stops the animation at the given point of it. The faster it plays, the further it still goes, for
    /// example with a mod that changes the reload speed.
    /// </summary>
    public bool Reached(float point, float time, float length) =>
        (point - time) * Mathf.Clamp(length, 0.2f, 10f) <= BrakeSeconds / 2f * Mathf.Clamp(animator.speed, 0.1f, 5f);

    /// <summary>Call every frame.</summary>
    public void Hold()
    {
        if (_active != this)
        {
            _active?.Release();
            _speed = animator.speed;
            _factor = 1f;
            _active = this;
        }

        if (_factor > 0f)
        {
            _factor = Mathf.Max(0f, _factor - Time.deltaTime / BrakeSeconds);
            Write(_speed * _factor);
        }
    }

    public void Release()
    {
        if (_active != this)
        {
            return;
        }

        _active = null;
        try
        {
            Write(_speed);
        }
        catch
        {
            // the gun is gone from the hands, and its model as well
        }
    }

    private void Write(float speed)
    {
        _writing = true;
        try
        {
            animator.speed = speed;
        }
        finally
        {
            _writing = false;
        }
    }
}

/// <summary>Keeps the game and other mods from ending a pause, see <see cref="AnimatorHold.Filter"/>.</summary>
public sealed class AnimationSpeedPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.PropertySetter(typeof(UnityAnimatorWrapper), nameof(UnityAnimatorWrapper.speed));

    [PatchPrefix]
    private static void Prefix(UnityAnimatorWrapper __instance, ref float value) =>
        value = AnimatorHold.Filter(__instance.Pointer, value);
}
