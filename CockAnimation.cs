using EFT.InventoryLogic;
using UnityEngine;
using Controller = EFT.Player.FirearmController;

namespace ManualReloading;

/// <summary>
/// The animations that chamber the first round. Normally they only play as the last part of a reload. Which one a gun
/// has is looked up once per type of gun. 0 means none.
/// </summary>
internal sealed record CockAnimation(int Charge, int Catch)
{
    /// <summary>
    /// How much of the animation to skip when the gun is in its normal position. The parts of a reload start with the hand
    /// down at the magazine, so it would first jump there.
    /// </summary>
    public float ChargeStart { get; private init; }

    public float CatchStart { get; private init; }

    /// <summary>
    /// Where to leave the animation for the normal position, from 0 to 1. Only for one that would go on with taking the
    /// magazine out. 0: it ends by itself.
    /// </summary>
    public float LeaveAt { get; private init; }

    private const float BeforeMagazine = 0.8f;

    /// <summary>What the game plays for racking a loaded gun. 0 if it has none.</summary>
    public int GameRack { get; private init; }

    private bool Shorten { get; init; }

    /// <summary>How much of the game's own to skip, so that the player does not look into the chamber first.</summary>
    public float GameStart(Animator animator) => Shorten && GameRack != 0 ? AfterLook(animator, GameRack) : 0f;

    /// <summary>The hand needs this much of the animation, about half a second, to reach the bolt. With less it does not get there in time.</summary>
    private const float ReachForBolt = 0.28f;

    private static readonly int StartWithRacking = Hashes("RELOAD START CHARGE")[0];

    private static readonly int[] ReleaseCatch = Hashes("RELOAD CATCH END TO IDLE", "RELOAD CATCH END IDLE",
        "RELOAD CATCH END", "RELOAD CATCH ALT TO IDLE", "RELOAD CATCH ALT END", "RELOAD CATCH TO IDLE", "RELOAD CATCH");

    private static readonly int[] PullHandle = Hashes("RELOAD CHARGE END TO IDLE", "RELOAD CHARGE TO IDLE",
        "CHARGE END TO IDLE", "RELOAD CHARGE END", "RELOAD CHARGE", "RELOAD CHARGE END MAG", "RECHAMBER");

    private static readonly Dictionary<(string Id, bool SemiAuto, RackStyle Style, bool ByRound), CockAnimation> Known = new();

    // The Benelli M3 has one for each of its two modes.
    private static readonly int[] RackFromRest = Hashes("RECHAMBER", "PA RECHAMBER");
    /// <summary>
    /// How a bolt-action is worked after a shot. Racking with an empty chamber looks the same. For the DVL-10, the TOZ-106
    /// and others the game uses the animation of clearing a jam for that, in which the gun is turned to look inside.
    /// </summary>
    private static readonly int[] WorkBolt = Hashes("FIRE RELOAD");

    private static readonly int[] RackSemiAuto = Hashes("RECHAMBER", "SA RECHAMBER");

    private static readonly int InventoryOpen = Animator.StringToHash("Inventory");
    private static readonly int NewMagazineType = Animator.StringToHash("RelTypeNew");
    private static readonly int ReloadInDrum = Hashes("RELOAD IN DRUM")[0];
    private static readonly int ReloadEnd = Hashes("RELOAD END")[0];
    private static readonly int ReloadEndInventory = Hashes("RELOAD INVENTORY END")[0];
    private static readonly int StraightToMagazineIn = Hashes("INV TO MAG IN CHARGE")[0];

    /// <summary>Some open-bolt guns rack before the magazine is swapped. The same movement without that.</summary>
    private static readonly Dictionary<int, int> Starts = new()
    {
        [Hashes("RELOAD START CHARGE")[0]] = Hashes("RELOAD START")[0],
        [Hashes("RELOAD START EMPTY CHARGE")[0]] = Hashes("RELOAD START EMPTY")[0],
        [Hashes("INV TO RELOAD CHARGE")[0]] = Hashes("INV TO RELOAD")[0],
        [StraightToMagazineIn] = Hashes("RELOAD IN")[0],
    };

    public bool Exists => Charge != 0;

    /// <summary>The game would play a different one for racking a loaded gun.</summary>
    public bool ReplacesGame => Exists && !FromRest(Charge);

    /// <summary>Null while the animator is not ready to be read.</summary>
    public static CockAnimation? For(Controller controller)
    {
        var weapon = controller.Item;
        var byRound = Guns.ByRound(weapon);
        var id = (weapon.StringTemplateId, weapon.SelectedFireMode == Weapon.EFireMode.semiauto, Plugin.Racking.Value, byRound);
        if (Known.TryGetValue(id, out var known))
        {
            return known;
        }

        var animator = Guns.UnityAnimator(controller);
        if (animator == null || !animator.isInitialized)
        {
            return null;
        }

        // Guns that fire from an open bolt have no chamber, there the bolt only has to be pulled back.
        var done = weapon.HasChambers ? "AddAmmoInChamber" : "Arm";
        var charge = 0;
        var jam = weapon.HasChambers && RacksLikeAJam(animator);
        var shorten = jam && Plugin.Racking.Value != RackStyle.JamClearing;
        if (weapon.HasChambers)
        {
            // Starts and ends in the normal position. The last part of a reload does not.
            charge = weapon.BoltAction ? Find(animator, WorkBolt, done) : 0;
            if (charge == 0 && Plugin.Racking.Value == RackStyle.Normal && jam)
            {
                charge = Find(animator, PullHandle, done);
            }

            charge = charge != 0 ? charge : Find(animator, id.Item2 ? RackSemiAuto : RackFromRest, done);
        }

        charge = charge != 0 || byRound ? charge : Find(animator, PullHandle, done);
        var release = byRound ? 0 : Find(animator, ReleaseCatch, done);
        // Without its own animation for a bolt that is locked back, use one in which the bolt gets there anyway.
        var close = release != 0 || byRound || (charge != 0 && GunEvents.Has(animator, charge, "OnBoltCatch"))
            ? release : Find(animator, PullHandle, done);
        close = close != 0 ? close : charge;
        charge = charge != 0 ? charge : release;
        // The last part of the AA-12's reload only touches the bolt. It is really pulled at the start of one.
        var fromStart = !weapon.HasChambers && charge != 0 && !GunEvents.MovesBolt(animator, charge)
            && Find(animator, new[] { StartWithRacking }, done) != 0 && GunEvents.MovesBolt(animator, StartWithRacking);
        if (fromStart)
        {
            charge = close = StartWithRacking;
        }

        known = new CockAnimation(charge, close)
        {
            LeaveAt = fromStart ? BeforeMagazine : 0f,
            ChargeStart = StartOf(animator, charge, done, shorten),
            CatchStart = StartOf(animator, close, done, shorten),
            GameRack = weapon.HasChambers ? Find(animator, id.Item2 ? RackSemiAuto : RackFromRest, done) : 0,
            Shorten = shorten,
        };
        Known[id] = known;
        if (!known.Exists)
        {
            Plugin.LogSource.LogInfo($"{weapon.StringTemplateId} has no animation for cocking it, so it is cocked as part of the reload.");
        }

        return known;
    }

    /// <summary>For an animation that racks an open-bolt gun: the one to play instead. 0 if this one does not rack.</summary>
    public static int WithoutRacking(Animator animator, int state, int idle)
    {
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        if (!GunEvents.Has(animator, state, "Arm"))
        {
            return 0;
        }

        if (Starts.TryGetValue(state, out var start) && animator.HasState(layer, start))
        {
            var drum = state == StraightToMagazineIn && animator.HasState(layer, ReloadInDrum)
                && animator.GetFloat(NewMagazineType) > 0f;
            return drum ? ReloadInDrum : start;
        }

        var end = animator.GetBool(InventoryOpen) ? ReloadEndInventory : ReloadEnd;
        return animator.HasState(layer, end) ? end : idle;
    }

    private static bool FromRest(int state) => Array.IndexOf(RackFromRest, state) >= 0 || Array.IndexOf(RackSemiAuto, state) >= 0;

    /// <summary>The gun has no racking animation of its own, so the game shows the one for clearing a jam.</summary>
    private static bool RacksLikeAJam(Animator animator)
    {
        try
        {
            var jam = false;
            foreach (var clip in animator.runtimeAnimatorController.animationClips)
            {
                var name = clip == null ? "" : clip.name;
                if (name.Contains("rechamber", StringComparison.OrdinalIgnoreCase) || name.Contains("rechember", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                jam |= name.Contains("misfire", StringComparison.OrdinalIgnoreCase) || name.Contains("missfire", StringComparison.OrdinalIgnoreCase);
            }

            return jam;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not read the names of the animations: {ex.Message}");
            return true;
        }
    }

    /// <summary>Shortly before the bolt moves, when the hand is on its way there.</summary>
    private static float StartOf(Animator animator, int state, string done, bool shorten)
    {
        if (shorten && FromRest(state))
        {
            return AfterLook(animator, state);
        }

        if (state == 0 || state == StartWithRacking || state == WorkBolt[0] || FromRest(state))
        {
            return 0f;
        }

        var moves = done == "Arm" ? 0f : GunEvents.TimeOf(animator, state, "OffBoltCatch");
        var ends = GunEvents.TimeOf(animator, state, done); // must not be skipped, or the game would wait for it
        var start = Mathf.Min((moves > 0f ? Mathf.Min(moves, ends) : ends) * 0.6f, 0.25f);
        var bolt = Array.IndexOf(PullHandle, state) >= 0 ? GunEvents.BoltStarts(animator, state) : 0f;
        return bolt > 0f ? Mathf.Clamp(bolt - ReachForBolt, Mathf.Min(start, 0.01f), start) : start;
    }

    /// <summary>In the animation of clearing a jam the gun is turned to look at it before the bolt is pulled.</summary>
    private static float AfterLook(Animator animator, int state)
    {
        var start = GunEvents.BoltStarts(animator, state) - ReachForBolt;
        foreach (var needed in new[] { "DelAmmoChamber", "ShellEject", "AddAmmoInChamber" })
        {
            var time = GunEvents.TimeOf(animator, state, needed);
            start = time > 0f ? Mathf.Min(start, time - ReachForBolt) : start; // the game waits for these
        }

        return Mathf.Max(start, 0f);
    }

    private static int Find(Animator animator, int[] states, string done)
    {
        foreach (var state in states)
        {
            if (animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, state) && GunEvents.Has(animator, state, done))
            {
                return state;
            }
        }

        return 0;
    }

    private static int[] Hashes(params string[] names) => names.Select(n => Animator.StringToHash("Hands." + n)).ToArray();
}
