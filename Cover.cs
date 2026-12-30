using UnityEngine;
using Controller = EFT.Player.FirearmController;

namespace ManualReloading;

/// <summary>
/// Belt-fed guns have a cover over the belt. Where it is open during a reload is looked up once per type of gun, from
/// the sounds of the animations.
/// </summary>
/// <param name="OpenAt">For each animation that takes the belt out: the cover is open, the belt still in. From 0 to 1.</param>
/// <param name="CloseAt">In the animation that puts one in: the new belt is in, the cover still open.</param>
internal sealed record Cover(Dictionary<int, float> OpenAt, float CloseAt)
{
    // At these times the left hand rests on the belt. Any earlier or later it is on its way and would hang in the air.
    private const float AfterBeltOut = 0.025f;
    private const float AfterOpening = 0.25f;
    private const float AfterSound = 0.06f;
    private const float BeforeClosing = 0.08f;

    private static readonly int ReloadStart = Animator.StringToHash("Hands.RELOAD START");
    private static readonly int ReloadIn = Animator.StringToHash("Hands.RELOAD IN");
    private static readonly int Opening = Animator.StringToHash("Hands.OPEN COVER");
    private static readonly int Closing = Animator.StringToHash("Hands.CLOSE COVER");

    private static readonly int[] TakeOut = new[] { "RELOAD OUT", "RELOAD OUT EMPTY", "RELOAD OUT PLUS ONE" }
        .Select(name => Animator.StringToHash("Hands." + name)).ToArray();

    private static readonly Dictionary<string, Cover?> Known = new();

    /// <summary>Null if the gun has no cover, or if opening and closing it are not steps of their own.</summary>
    public static Cover? For(Controller controller)
    {
        if (!Plugin.ManualCover.Value || !Plugin.KeepPose.Value || !Plugin.ManualMagazines.Value || !Guns.Handles(controller))
        {
            return null;
        }

        var id = controller.Item.StringTemplateId;
        if (Known.TryGetValue(id, out var known))
        {
            return known;
        }

        var animator = Guns.UnityAnimator(controller);
        if (animator == null || !animator.isInitialized)
        {
            return null;
        }

        known = Read(animator);
        Known[id] = known;
        return known;
    }

    private static Cover? Read(Animator animator)
    {
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        if (!animator.HasState(layer, Closing) || !animator.HasState(layer, ReloadStart) || !animator.HasState(layer, ReloadIn))
        {
            return null;
        }

        var closeAt = GunEvents.SoundTime(animator, ReloadIn, "CloseCover", "CloseDust", "CoverClose", "DustClose") - BeforeClosing;
        if (closeAt <= GunEvents.TimeOf(animator, ReloadIn, "MagShow"))
        {
            return null;
        }

        // Guns without an animation for only opening it, like the M60E4, have it open before the belt is taken out, and
        // then take it out sooner.
        var opensEarly = !animator.HasState(layer, Opening);
        var openAt = new Dictionary<int, float>();
        foreach (var state in TakeOut)
        {
            var opens = animator.HasState(layer, state) ? GunEvents.SoundTime(animator, state, "OpenCover", "OpenDust", "CoverOpen", "DustOpen") : 0f;
            if (opens <= 0f)
            {
                continue;
            }

            var beltOut = GunEvents.SoundTime(animator, state, "BeltOut");
            var at = opensEarly ? opens + AfterSound : beltOut > opens ? beltOut + AfterBeltOut : opens + AfterOpening;
            if (at < GunEvents.TimeOf(animator, state, "MagOut"))
            {
                openAt[state] = at;
            }
        }

        return openAt.Count > 0 ? new Cover(openAt, closeAt) : null;
    }
}
