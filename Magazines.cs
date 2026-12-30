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
            // Without space for it the magazine stays in, as with the game's own key.
            if (!translator.UnloadMag())
            {
                Plugin.LogSource.LogInfo("The magazine stays in, the game can't put it away. Is there space for it?");
                return false;
            }

            _putAway = old;
            return true;
        }

        var player = controller._player;
        if (!CanMoveItems(player) || !player.InventoryController.CanThrow(old))
        {
            return false;
        }

        player.InventoryController.ThrowItem(old, false, Callbacks.Nothing);
        return true;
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
