using EFT.InventoryLogic;
using UnityEngine;
using Controller = EFT.Player.FirearmController;

namespace ManualReloading;

/// <summary>
/// Guns with one barrel that opens, like the MP-18 and the FN40GL. The game reloads them in one go, which is split into opening,
/// inserting and closing.
/// </summary>
internal static class BreakAction
{
    private const float BeforeLoaded = 0.12f;
    private const float BeforeClosing = 0.05f;

    private static readonly int ReloadIn = Animator.StringToHash("Hands.RELOAD IN");
    private static readonly int ReloadEnd = Animator.StringToHash("Hands.RELOAD END");
    private static readonly int[] Opening = { Animator.StringToHash("Hands.RELOAD START EMPTY"), Animator.StringToHash("Hands.RELOAD START") };

    // The FN40GL puts the grenade in and closes in one animation. It has one for each kind of start.
    private static readonly int[] InAndClose = new[] { "RELOAD IN END 0", "RELOAD IN END 1", "RELOAD IN 0", "RELOAD IN 1" }
        .Select(name => Animator.StringToHash("Hands." + name)).ToArray();

    private static readonly int[] TubeOpening = new[] { "RELOAD START EMPTY BARREL", "RELOAD START SHELL IN CHAMBER", "RELOAD START AMMO IN CHAMBER" }
        .Select(name => Animator.StringToHash("Hands." + name)).ToArray();

    private static readonly Dictionary<string, float> Known = new();

    /// <summary>Closing it is up to the rack key, unless one key does everything.</summary>
    public static bool ReloadCloses => Keys.EveryStep;

    /// <summary>The animation that puts the new round in.</summary>
    public static bool Loads(int state) => state == ReloadIn || Array.IndexOf(InAndClose, state) >= 0;

    public static bool Is(Controller controller) => InsertedAt(controller) > 0f;

    /// <summary>
    /// When the new round is in and the hand still on it, in the animation that puts it in. From 0 to 1, or 0 if this is
    /// not such a gun or there are no pauses.
    /// </summary>
    public static float InsertedAt(Controller controller)
    {
        if (!Plugin.KeepPose.Value || !Guns.HasOneBarrel(controller))
        {
            return 0f;
        }

        var id = controller.Item.StringTemplateId;
        if (Known.TryGetValue(id, out var known))
        {
            return known;
        }

        var animator = Guns.UnityAnimator(controller);
        if (animator == null || !animator.isInitialized)
        {
            return 0f;
        }

        known = Read(animator);
        Known[id] = known;
        return known;
    }

    private static float Read(Animator animator)
    {
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        if (TubeOpening.All(state => animator.HasState(layer, state) && GunEvents.SoundTime(animator, state, "Open") > 0f)
            && InAndClose.All(state => animator.HasState(layer, state)))
        {
            return ReadTube(animator);
        }

        if (!animator.HasState(layer, ReloadIn) || !animator.HasState(layer, ReloadEnd)
            || GunEvents.SoundTime(animator, ReloadEnd, "BarrelClose") <= 0f
            || !Opening.Any(state => animator.HasState(layer, state) && GunEvents.SoundTime(animator, state, "BarrelOpen") > 0f))
        {
            return 0f;
        }

        var at = GunEvents.TimeOf(animator, ReloadIn, "AddAmmoInChamber") - BeforeLoaded;
        return at > GunEvents.TimeOf(animator, ReloadIn, "MagShow") ? at : 0f;
    }

    /// <summary>
    /// Here the grenade is only all the way in once it counts for the game, so stop after that, right before the hand
    /// goes to close the tube.
    /// </summary>
    private static float ReadTube(Animator animator)
    {
        var state = InAndClose[0];
        var loaded = GunEvents.TimeOf(animator, state, "AddAmmoInChamber");
        var closes = Math.Min(GunEvents.SoundTime(animator, state, "HandOn"), GunEvents.SoundTime(animator, state, "Close"));
        var at = closes - BeforeClosing;
        return loaded > 0f && at > loaded ? at : 0f;
    }
}
