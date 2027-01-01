using EFT;
using EFT.InventoryLogic;
using Controller = EFT.Player.FirearmController;

namespace ManualReloading;

/// <summary>Takes the magazine out as a step of its own and remembers which one the game wanted to put in.</summary>
internal static class Magazines
{
    private static Magazine? _chosen;
    private static ItemAddress? _place;
    private static string _weaponId = "";
    private static Magazine? _putAway;

    /// <summary>The player pressed the quick reload key. The game also does a quick reload by itself while stunned.</summary>
    public static bool Quick { get; set; }

    /// <summary>Set while the game handles the reload key. Reloads started from the inventory stay as they are.</summary>
    public static FirearmHandsInputTranslator? Key { get; set; }

    /// <summary>
    /// The reload key was pressed with a magazine in, on a gun that also takes single rounds. If the game finds a spare
    /// magazine nothing happens, because the old one has to come out first. Otherwise it loads the rounds.
    /// </summary>
    public static bool OnlyRounds { get; set; }

    public static bool TakeOut(Controller controller, Magazine next, bool drop)
    {
        if (!Remove(controller, Key!, drop))
        {
            return false;
        }

        _chosen = next;
        _place = next.CurrentAddress;
        _weaponId = controller.Item.Id;
        Step.Begin(StepKind.MagazineOut, controller);
        return true;
    }

    /// <summary>For the key that only takes the magazine out. Which one goes in next is then up to the game.</summary>
    public static bool Unload(Controller controller, FirearmHandsInputTranslator translator)
    {
        if (!Remove(controller, translator, false))
        {
            return false;
        }

        _chosen = null;
        _place = null;
        Step.Begin(StepKind.MagazineOut, controller);
        return true;
    }

    private static bool Remove(Controller controller, FirearmHandsInputTranslator translator, bool drop)
    {
        var old = controller.Item.GetCurrentMagazine();
        _putAway = null;
        if (!drop)
        {
            if (translator.UnloadMag())
            {
                _putAway = old;
                return true;
            }

            // With UI Fixes in-place swap enabled, normal unload (Alt+R) must never drop the magazine on the ground.
            if (TyfonCompat.SwapsMags)
            {
                Plugin.LogSource.LogInfo(
                    $"Keeping {old?.ShortName ?? "magazine"} in gun: no rig space and in-place swap unavailable ({TyfonCompat.LastFailReason}).");
                return false;
            }

            // The game would keep it in the gun. If the only problem is that no pocket has space, it falls to the ground.
            var weapon = controller.Item;
            var hasSpace = old != null && HasSpace(controller._player, old);
            if (old == null || weapon.MalfState.State == Weapon.EMalfunctionState.Feed
                || controller._player.MovementContext.StationaryWeapon != null || hasSpace)
            {
                return false;
            }
        }

        var player = controller._player;
        if (!CanMoveItems(player) || !player.InventoryController.CanThrow(old))
        {
            return false;
        }

        Plugin.LogSource.LogInfo($"Dropping magazine {old?.ShortName} (drop={drop}, quick={Quick}).");
        player.InventoryController.ThrowItem(old, false, Callbacks.Nothing);
        return true;
    }

    /// <summary>The reload key would take the magazine out, but there is no space for it.</summary>
    public static bool MustDrop(Controller controller) =>
        controller.Item.GetCurrentMagazine() is { } magazine && !HasSpace(controller._player, magazine);

    /// <summary>Asks the game the same as it does itself before it puts a magazine away.</summary>
    private static bool HasSpace(Player player, Magazine magazine)
    {
        var grids = player.InventoryController.Inventory.Equipment.GetPrioritizedGridsForUnloadedObject();
#if SPT5
        var all = grids.GetEnumerator();
        var next = all.Cast<Il2CppSystem.Collections.IEnumerator>();
#else
        using var all = grids.GetEnumerator();
        var next = all;
#endif
        while (next.MoveNext())
        {
            if (all.Current != null && all.Current.FindLocationForItem(magazine) != null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The game's own quick reload. It drops the magazine, and UI Fixes does not turn it into a swap.</summary>
    public static void DropAndReload(FirearmHandsInputTranslator translator)
    {
        Key = translator;
        Quick = true;
        try
        {
            translator.QuickReload();
        }
        finally
        {
            Key = null;
        }
    }

    /// <summary>The player let go of the magazine that was just taken out, so it falls to the ground.</summary>
    public static void DropLast(Controller controller)
    {
        var magazine = _putAway;
        _putAway = null;
        var player = controller._player;
        if (magazine == null || controller.Item.GetCurrentMagazine()?.Id == magazine.Id || !CanMoveItems(player)
            || magazine.CurrentAddress?.GetOwner()?.ID != player.InventoryController.ID || !player.InventoryController.CanThrow(magazine))
        {
            return;
        }

        Plugin.LogSource.LogInfo($"Dropping magazine {magazine.ShortName} (unload interrupted by click).");
        player.InventoryController.ThrowItem(magazine, false, Callbacks.Nothing);
    }

    /// <summary>In the hideout the player shoots with copies of the gear, so nothing is lost there. The real gear is left alone.</summary>
    public static bool CanMoveItems(Player player) => player.TryCast<HideoutPlayer>() is not { } hideout
        || player.InventoryController.Pointer == hideout.ShootingRangeInventory?.Pointer;

    /// <summary>
    /// The game takes the fullest magazine, which could be the one that was just taken out. Gives the one it chose before
    /// that, if it is still in the same place.
    /// </summary>
    public static Magazine Choose(Controller controller, Magazine fullest)
    {
        var chosen = _chosen;
        var same = chosen != null && _weaponId == controller.Item.Id && chosen.Count > 0
            && chosen.CurrentAddress != null && chosen.CurrentAddress.Equals(_place);
        _chosen = null;
        _place = null;
        return same ? chosen! : fullest;
    }
}
