using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using ReloadBarrel = EFT.Player.FirearmController.ReloadSingleBarrelOperation;

namespace ManualReloading;

/// <summary>
/// The game finishes the reload of a break-action gun at once when it is put away. If the player had not put the new
/// round in yet, it goes back into the gear as soon as the gun is out of the hands.
/// </summary>
internal static class Unfinished
{
    private const float GiveUpSeconds = 10f;

    private static Weapon? _weapon;
    private static string _round = "";
    private static float _until;

    public static void Add(Weapon weapon)
    {
        if (weapon.Chambers[0].ContainedItem?.TryCast<Ammo>() is { IsUsed: false } round)
        {
            _weapon = weapon;
            _round = round.Id;
            _until = Time.time + GiveUpSeconds;
        }
    }

    /// <param name="drawing">The gun is about to be drawn again, so there is no more time to wait.</param>
    public static void Tick(bool drawing = false)
    {
        if (_weapon is not { } weapon)
        {
            return;
        }

        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null || Time.time > _until)
            {
                _weapon = null;
                return;
            }

            if (!drawing && player.HandsController?.TryCast<Controller>()?.Item?.Id == weapon.Id)
            {
                return;
            }

            _weapon = null;
            var round = weapon.Chambers[0].ContainedItem?.TryCast<Ammo>();
            if (round == null || round.IsUsed || round.Id != _round
                || weapon.CurrentAddress?.GetOwner()?.ID != player.InventoryController.ID || !Magazines.CanMoveItems(player))
            {
                return;
            }

            Looted.PutAway(round, player);
        }
        catch (Exception ex)
        {
            _weapon = null;
            Plugin.LogSource.LogError($"Could not put the round back: {ex}");
        }
    }
}

/// <summary>Putting a break-action gun away halfway must not load it for free.</summary>
public sealed class PutAwayOpenPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ReloadBarrel), nameof(ReloadBarrel.FastForward));

    [PatchPrefix]
    private static void Prefix(ReloadBarrel __instance, out bool __state)
    {
        __state = false;
        try
        {
            __state = __instance._onHideAction != null && __instance.State != Player.EOperationState.Finished
                && Step.LeavesEmpty(__instance.Controller, __instance._reloadSingleBarrelResult?.HasOldAmmoInChamber == true);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not look at the open gun: {ex}");
        }
    }

    [PatchPostfix]
    private static void Postfix(ReloadBarrel __instance, bool __state)
    {
        if (__state)
        {
            Unfinished.Add(__instance.Controller.Item);
        }
    }
}
