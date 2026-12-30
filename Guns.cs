using AnimationSystem;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using Idling = EFT.Player.FirearmController.Idling;

namespace ManualReloading;

internal static class Guns
{
    public static Animator? UnityAnimator(Controller controller) =>
        (controller.FirearmsAnimator?.Animator as Il2CppObjectBase)?.TryCast<UnityAnimatorWrapper>()?.Animator;

    /// <summary>
    /// True for the local player's guns with a magazine that is swapped as a whole. Guns loaded round by round keep the
    /// game's reload. A jammed gun does too, because there reloading is part of clearing the jam.
    /// </summary>
    public static bool Handles(Controller? controller) => IsUsable(controller) && !ByRound(controller!.Item)
        && controller.Item.ReloadMode != Weapon.EReloadMode.OnlyBarrel;

    /// <summary>
    /// Guns like the AXMC, Model 700 and SKS can be loaded both ways. The game goes by the magazine that is in, and
    /// without one it calls them guns that are loaded round by round. But then only a magazine can go in.
    /// </summary>
    public static bool ByRound(Weapon weapon) =>
        weapon.ReloadMode == Weapon.EReloadMode.InternalMagazine && weapon.GetCurrentMagazine() != null;

    /// <summary>
    /// True for the local player's guns that are loaded round by round into a tube or a fixed magazine, such as pump
    /// shotguns and the Mosin. Only their first round is up to this mod.
    /// </summary>
    public static bool LoadsByRound(Controller? controller) =>
        IsUsable(controller) && ByRound(controller!.Item) && controller.Item.Chambers.Length == 1;

    /// <summary>True for the local player's guns that take a single round straight into the barrel.</summary>
    public static bool HasOneBarrel(Controller? controller) =>
        IsUsable(controller) && controller!.Item.ReloadMode == Weapon.EReloadMode.OnlyBarrel && controller.Item.Chambers.Length == 1;

    /// <summary>
    /// True for the local player's revolvers and grenade launchers with a cylinder. Revolver shotguns belong to
    /// ManualShotguns.
    /// </summary>
    public static bool HasCylinder(Controller? controller) =>
        IsUsable(controller) && controller!.Item.WeapClass != "shotgun"
        && controller.Item.AmmoCaliber is not ("Caliber12g" or "Caliber20g" or "Caliber23x75")
        && controller.Item.GetCurrentMagazine()?.TryCast<CylinderMagazine>() != null;

    public static bool IsRevolver(Controller? controller) =>
        HasCylinder(controller) && controller!.Item.WeapClass != "grenadeLauncher";

    /// <summary>True for the guns that this mod can leave with an empty chamber until the player racks them.</summary>
    public static bool Racks(Controller? controller) => Handles(controller) || LoadsByRound(controller);

    private static bool IsUsable(Controller? controller)
    {
        if (!Plugin.Enabled.Value || controller == null || controller._player?.IsYourPlayer != true)
        {
            return false;
        }

        var weapon = controller.Item;
        return weapon != null && !weapon.IsStationaryWeapon && !weapon.IsOneOff
            && weapon.MalfState.State == Weapon.EMalfunctionState.None;
    }

    /// <summary>There are rounds in the magazine, but the gun can't fire them yet.</summary>
    public static bool NeedsCocking(Weapon weapon)
    {
        var magazine = weapon.GetCurrentMagazine();
        return magazine != null && magazine.Count > 0
            && (weapon.HasChambers
                ? weapon.ChamberAmmoCount == 0 && magazine.IsAmmoCompatible(weapon.Chambers)
                : !weapon.Armed);
    }

    /// <summary>The gun is in its normal position and ready for the next step.</summary>
    public static bool IsIdle(Controller controller)
    {
        var animator = UnityAnimator(controller);
        return animator != null && controller.CurrentOperation?.TryCast<Idling>() != null
            && StateOf(animator) == IdleState(controller);
    }

    /// <summary>
    /// Like IsIdle, but also right after pulling the trigger of an empty gun and while the hands play around with it.
    /// Those animations have nothing left to do, so racking can cut them short.
    /// </summary>
    public static bool CanRack(Controller controller)
    {
        var animator = UnityAnimator(controller);
        return animator != null && controller.CurrentOperation?.TryCast<Idling>() != null
            && StateOf(animator) is var state && (state == IdleState(controller) || Interruptible.Contains(state));
    }

    private static readonly HashSet<int> Interruptible = new[] { "TOO IDLE", "DRY FIRE", "DRY FIRE CATCH", "DRY FIRE DISARMED" }
        .Select(name => Animator.StringToHash("Hands." + name)).ToHashSet();

    public static int IdleState(Controller controller) => Animator.StringToHash(controller.FirearmsAnimator.FullIdleStateName);

    /// <summary>The state the hands are in, or on their way to.</summary>
    public static int StateOf(Animator animator)
    {
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        return animator.IsInTransition(layer)
            ? animator.GetNextAnimatorStateInfo(layer).fullPathHash
            : animator.GetCurrentAnimatorStateInfo(layer).fullPathHash;
    }

    /// <summary>The game moves the first round into the chamber as soon as a magazine goes in. Puts it back.</summary>
    public static bool ReturnRound(Weapon weapon)
    {
        var chamber = weapon.Chambers[0];
        var round = chamber.ContainedItem;
        var rounds = weapon.GetCurrentMagazine()?.Cartridges;
        if (round == null || rounds == null)
        {
            return false;
        }

        chamber.RemoveItem();
        if (chamber.ContainedItem != null)
        {
            return false;
        }

        var top = rounds.Count > 0 ? rounds.Last : null;
        if (top != null && top.StringTemplateId == round.StringTemplateId)
        {
            top.StackObjectsCount += round.StackObjectsCount;
        }
        else
        {
            rounds.Add(round, false);
        }

        return true;
    }
}
