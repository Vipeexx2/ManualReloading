using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
#if SPT5
using GameList = Il2CppSystem.Collections.Generic.List<EFT.InventoryLogic.Item>;
using GearList = Il2CppSystem.Collections.Generic.List<EFT.InventoryLogic.CompoundItem>;
using GearItems = Il2CppSystem.Collections.Generic.IEnumerable<EFT.InventoryLogic.CompoundItem>;
#else
using GameList = System.Collections.Generic.List<EFT.InventoryLogic.Item>;
using GearList = System.Collections.Generic.List<EFT.InventoryLogic.CompoundItem>;
using GearItems = System.Collections.Generic.IEnumerable<EFT.InventoryLogic.CompoundItem>;
#endif

namespace ManualReloading;

/// <summary>Empties the chamber of guns the player picks up in a raid. Works for every gun with a magazine.</summary>
internal static class Looted
{
    /// <summary>The guns the player brought or already picked up. They stay as they are.</summary>
    private static readonly HashSet<string> Known = new();
    private static readonly List<Weapon> Waiting = new();

    /// <summary>The guns that scavs, PMCs and other bots had in their hands, on the back or in the holster.</summary>
    private static readonly HashSet<string> Used = new();

    private static readonly EquipmentSlot[] WeaponSlots =
        { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };
    private static GameWorld? _raid;
    private static string _owner = "";

    public static void RaidStarted(GameWorld world)
    {
        Known.Clear();
        Used.Clear();
        Waiting.Clear();
        _raid = null;
        var player = world.MainPlayer;
        if (player == null || player.TryCast<HideoutPlayer>() != null)
        {
            return;
        }

        foreach (var weapon in WeaponsIn(player.InventoryController.Inventory.Equipment))
        {
            Known.Add(weapon.Id);
        }

        _owner = player.InventoryController.ID;
        _raid = world;
    }

    /// <summary>Whoever carried a gun to use it had it ready. Remembers which ones those were.</summary>
    public static void Died(Player player)
    {
        if (_raid is null || !player.IsAI)
        {
            return;
        }

        foreach (var slot in WeaponSlots)
        {
            if (player.InventoryController.Inventory.Equipment.GetSlot(slot)?.ContainedItem?.TryCast<Weapon>() is { } weapon)
            {
                Used.Add(weapon.Id);
            }
        }
    }

    public static void Added(AddItemEventArgs args)
    {
        if (_raid is null || args.Status != CommandStatus.Succeed || args.Item?.TryCast<CompoundItem>() is not { } item
            || _raid == null || args.To?.GetOwner()?.ID != _owner)
        {
            return;
        }

        foreach (var weapon in WeaponsIn(item))
        {
            if (Known.Add(weapon.Id) && Plugin.EmptyLooted.Value && Plugin.Enabled.Value)
            {
                Waiting.Add(weapon);
            }
        }
    }

    /// <summary>The game is still busy with the pickup when it reports it, so this happens a moment later.</summary>
    public static void EmptyWaiting()
    {
        if (Waiting.Count == 0)
        {
            return;
        }

        var weapons = Waiting.ToArray();
        Waiting.Clear();
        var player = _raid == null ? null : _raid.MainPlayer;
        if (player == null)
        {
            return;
        }

        foreach (var weapon in weapons)
        {
            try
            {
                if (Used.Contains(weapon.Id))
                {
                    MakeReady(weapon, player);
                }
                else
                {
                    Empty(weapon, player);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogError($"Could not change the chamber of a looted gun: {ex}");
            }
        }
    }

    /// <summary>Racks the gun of a dead bot if that was not done yet and there is a round for it.</summary>
    private static void MakeReady(Weapon weapon, Player player)
    {
        if (weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel || weapon.TryCast<Revolver>() != null || weapon.IsOneOff
            || weapon.MalfState.State != Weapon.EMalfunctionState.None || !Guns.NeedsCocking(weapon))
        {
            return;
        }

        if (weapon.HasChambers)
        {
            // A spent shell that is still in there has to be racked out by the player.
            if (weapon.Chambers.Length != 1 || weapon.Chambers[0].ContainedItem != null || weapon.ShellsInWeaponCount > 0)
            {
                return;
            }

            weapon.GetCurrentMagazine().Cartridges.PopTo(player.InventoryController, weapon.Chambers[0].CreateItemAddress());
            weapon.RaiseRefreshEvent(true, true);
        }

        weapon.Armed = true;
    }

    private static void Empty(Weapon weapon, Player player)
    {
        // Break-action guns and revolvers have nothing but chambers, and a jam belongs to the round that is in there.
        if (weapon.ReloadMode == Weapon.EReloadMode.OnlyBarrel || weapon.TryCast<Revolver>() != null || weapon.IsOneOff
            || weapon.MalfState.State != Weapon.EMalfunctionState.None)
        {
            return;
        }

        if (!weapon.HasChambers)
        {
            if (weapon.ReloadMode == Weapon.EReloadMode.ExternalMagazine)
            {
                weapon.Armed = false;
            }

            return;
        }

        var round = weapon.Chambers[0].ContainedItem?.TryCast<Ammo>();
        if (weapon.Chambers.Length != 1 || round == null || round.IsUsed)
        {
            return;
        }

        var magazine = weapon.GetCurrentMagazine();
        if (magazine != null && magazine.Count < magazine.MaxCount && magazine.Cartridges.CheckCompatibility(round))
        {
            Guns.ReturnRound(weapon);
            weapon.RaiseRefreshEvent(true, true);
            return;
        }

        PutAway(round, player);
    }

    /// <summary>Moves a round into the player's gear, or drops it if there is no space.</summary>
    public static void PutAway(Ammo round, Player player)
    {
        var inventory = player.InventoryController;
        var gear = new GearList();
        gear.Add(inventory.Inventory.Equipment);
        var place = ItemManipulator.QuickFindAppropriatePlace(round, inventory, gear.Cast<GearItems>(),
            ItemManipulator.EMoveItemOrder.ForcePush, true);
        if (place.Succeeded)
        {
            inventory.RunNetworkTransaction(place.Value.Cast<IOperationResult>(), Callbacks.Nothing);
        }
        else if (inventory.CanThrow(round))
        {
            inventory.ThrowItem(round, false, Callbacks.Nothing);
        }
    }

    private static List<Weapon> WeaponsIn(Item root)
    {
        var items = new GameList();
        root.GetAllItemsNonAlloc(items, false, true);
        var weapons = new List<Weapon>();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].TryCast<Weapon>() is { } weapon)
            {
                weapons.Add(weapon);
            }
        }

        return weapons;
    }
}

public sealed class RaidStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted));

    [PatchPostfix]
    private static void Postfix(GameWorld __instance)
    {
        try
        {
            Looted.RaidStarted(__instance);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not look at the guns at the start of the raid: {ex}");
        }
    }
}

public sealed class DeathPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.OnDead));

    [PatchPrefix]
    private static void Prefix(Player __instance)
    {
        try
        {
            Looted.Died(__instance);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not look at the guns of a dead bot: {ex}");
        }
    }
}

public sealed class PickedUpPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemController), nameof(ItemController.RaiseAddEvent));

    [PatchPostfix]
    private static void Postfix(AddItemEventArgs __0)
    {
        try
        {
            Looted.Added(__0);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not look at a picked up item: {ex}");
        }
    }
}
