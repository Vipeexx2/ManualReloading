using System.Reflection;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using Controller = EFT.Player.FirearmController;
using Idling = EFT.Player.FirearmController.Idling;

namespace ManualReloading;

/// <summary>
/// Compatibility with Tyfon's UI Fixes "Reload Magazines In-Place" settings.
///
/// Manual Reloading takes the old magazine out as a step of its own and, when there is no room for it,
/// drops it on the ground. When UI Fixes' "Reload Magazines In-Place" is enabled and a compatible spare
/// magazine in the rig can trade places with the current one, this performs the same in-place swap
/// transaction that UI Fixes uses so the old magazine is retained instead of dropped. Everything else
/// keeps Manual Reloading's normal step-by-step flow.
/// </summary>
internal static class TyfonCompat
{
    internal const string PluginGuid = "com.tyfon.uifixes";
    private const string AssemblyName = "Tyfon.UIFixes";
    private const string SettingsTypeName = "UIFixes.Settings";
    private const BindingFlags StaticAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static ConfigEntry<bool>? _swapItems;
    private static ConfigEntry<bool>? _swapMags;
    private static ConfigEntry<bool>? _alwaysSwapMags;
    private static bool _resolved;
    private static Controller? _skipPullOutController;
    private static string? _skipPullOutMagId;

    /// <summary>Short diagnostic reason when the last CanSwap/TrySwap check returned false.</summary>
    public static string LastFailReason { get; private set; } = "none";

    /// <summary>UI Fixes is installed and its "Reload Magazines In-Place" setting is enabled.</summary>
    public static bool SwapsMags
    {
        get
        {
            if (!_resolved)
            {
                Init();
            }

            return (_swapItems?.Value ?? true) && (_swapMags?.Value ?? false);
        }
    }

    /// <summary>UI Fixes is installed and its "Always Reload Magazines In-Place" setting is enabled.</summary>
    public static bool AlwaysSwapsMags => SwapsMags && (_alwaysSwapMags?.Value ?? false);

    public static void Init()
    {
        if (_resolved)
        {
            return;
        }

        _resolved = true;
        try
        {
            var assembly = FindUiFixesAssembly();
            if (assembly == null)
            {
                Plugin.LogSource.LogInfo("Tyfon UI Fixes not found, in-place magazine swap is off.");
                return;
            }

            var settings = assembly.GetType(SettingsTypeName);
            if (settings == null)
            {
                Plugin.LogSource.LogWarning("Tyfon UI Fixes found, but UIFixes.Settings was not found.");
                return;
            }

            _swapItems = ReadBoolSetting(settings, "SwapItems");
            _swapMags = ReadBoolSetting(settings, "SwapMags");
            _alwaysSwapMags = ReadBoolSetting(settings, "AlwaysSwapMags");

            if (_swapMags == null)
            {
                Plugin.LogSource.LogWarning("Tyfon UI Fixes found, but Settings.SwapMags was not found or not initialized.");
                return;
            }

            Plugin.LogSource.LogInfo(
                $"Tyfon UI Fixes detected (SwapItems={_swapItems?.Value}, SwapMags={_swapMags.Value}, AlwaysSwapMags={_alwaysSwapMags?.Value}).");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not read Tyfon UI Fixes settings, in-place swap is off: {ex}");
        }
    }

    /// <summary>Returns true if UI Fixes in-place swap is active and a valid swap partner exists for the current magazine.</summary>
    public static bool CanSwap(Controller controller) =>
        SwapsMags && TryPrepareSwap(controller, out _, out _, out _, out _);

    /// <summary>Clears any pending skip-pull-out flag if a deferred swap was cancelled or failed.</summary>
    public static void ClearSkipPullOut()
    {
        _skipPullOutController = null;
        _skipPullOutMagId = null;
    }

    /// <summary>
    /// Returns true once when a deferred in-place swap starts its internal PullOutMagOperation,
    /// because the pull-out animation already played during Step 1.
    /// </summary>
    public static bool ConsumeSkipPullOut(Controller? controller, Magazine? magazine)
    {
        if (controller == null || magazine == null || _skipPullOutController != controller
            || _skipPullOutMagId != magazine.Id)
        {
            return false;
        }

        ClearSkipPullOut();
        return true;
    }

    /// <summary>
    /// Swaps the weapon's current magazine with the fullest compatible spare magazine in the rig/pockets
    /// using the same ItemManipulator.Swap transaction as UI Fixes' SwapIfNoSpacePatch.
    /// Returns false when in-place swap is disabled or no compatible spare magazine can trade places.
    /// </summary>
    public static bool TrySwap(Controller controller, bool skipPullOut = false, Action? onFailed = null)
    {
        if (!SwapsMags)
        {
            return false;
        }

        try
        {
            if (!TryPrepareSwap(controller, out var inventory, out var swap, out var player, out var oldMag))
            {
                return false;
            }

            if (controller.Blindfire)
            {
                return false;
            }

            player.RemoveLeftHandItem(3f);
            player.MovementContext.PlayerAnimator.AnimatedInteractions.ForceStopInteractions();
            if (player.MovementContext.PlayerAnimator.AnimatedInteractions.IsInteractionPlaying)
            {
                return false;
            }

            if (!GameCanStartReload(controller))
            {
                return false;
            }

            controller.CurrentOperation.TryCast<Idling>()?.DisableAimingOnReload();
            controller.CurrentOperation.SetTriggerPressed(false);

            if (skipPullOut)
            {
                _skipPullOutController = controller;
                _skipPullOutMagId = oldMag.Id;
            }

            var callback = onFailed != null ? Callbacks.OnFailure(() =>
            {
                ClearSkipPullOut();
                onFailed();
            }) : Callbacks.Nothing;

            inventory.TryRunNetworkTransaction(swap, callback);
            return true;
        }
        catch (Exception ex)
        {
            ClearSkipPullOut();
            Plugin.LogSource.LogError($"Could not perform in-place magazine swap: {ex}");
            return false;
        }
    }

    private static bool TryPrepareSwap(Controller controller, out InventoryController inventory,
        out Diz.LanguageExtensions.OperationResult<SwapResult> swapResult, out Player player, out Magazine oldMag)
    {
        inventory = null!;
        swapResult = default!;
        player = controller._player;
        oldMag = null!;

        var weapon = controller.Item;
        if (weapon == null || player == null || !Magazines.CanMoveItems(player))
        {
            LastFailReason = $"weapon={weapon != null}, canMove={player != null && Magazines.CanMoveItems(player)}";
            return false;
        }

        var old = weapon.GetCurrentMagazine();
        var magazineSlot = weapon.GetMagazineSlot();
        if (old == null || magazineSlot == null
            || weapon.MalfState.State != Weapon.EMalfunctionState.None
            || player.MovementContext.StationaryWeapon != null)
        {
            LastFailReason = $"old={old != null}, slot={magazineSlot != null}, malf={weapon.MalfState.State}";
            return false;
        }

        oldMag = old;
        inventory = player.InventoryController;
        var candidates = CollectLoadedMagazines(inventory, magazineSlot, old);
        if (candidates.Count == 0)
        {
            LastFailReason = "no compatible loaded spare mag in rig/pockets";
            return false;
        }

        var slotAddress = magazineSlot.CreateItemAddress();
        var preferExactSlot = AlwaysSwapsMags;
        var lastSwapErr = "no space after removing candidate";

        foreach (var nextMag in candidates)
        {
            var magAddress = nextMag.Parent;
            var removed = ItemManipulator.Remove(nextMag, inventory, false);
            if (removed.Failed || removed.Value == null)
            {
                lastSwapErr = $"remove failed: {removed.Error}";
                continue;
            }

            GridItemAddress? targetAddress;
            try
            {
                targetAddress = FindBestSpace(player, old, preferExactSlot ? magAddress : null);
            }
            finally
            {
                removed.Value.RollBack();
            }

            if (targetAddress == null)
            {
                lastSwapErr = "old mag does not fit in vacated slot";
                continue;
            }

            var candidateSwap = ItemManipulator.Swap(old, targetAddress, nextMag, slotAddress, inventory, true);
            if (candidateSwap.Succeeded && candidateSwap.Value != null && candidateSwap.Value.CanExecute(inventory))
            {
                LastFailReason = "ok";
                swapResult = candidateSwap;
                return true;
            }

            lastSwapErr = $"swap failed: err={candidateSwap.Error}, canExec={candidateSwap.Value?.CanExecute(inventory)}";
        }

        LastFailReason = lastSwapErr;
        return false;
    }

    private static List<Magazine> CollectLoadedMagazines(InventoryController inventory, Slot magazineSlot, Magazine old)
    {
        var list = new List<Magazine>();
#if SPT5
        var reachable = inventory.GetReachableItemsOfType<Magazine>();
        var all = reachable.GetEnumerator();
        var next = all.Cast<Il2CppSystem.Collections.IEnumerator>();
        while (next.MoveNext())
        {
            var mag = all.Current;
            if (mag != null && mag.Id != old.Id && mag.Count > 0
                && ItemManipulator.CheckMoveIgnoringTargetItem(mag, magazineSlot, inventory).Succeeded)
            {
                list.Add(mag);
            }
        }
#else
        var reachable = new List<Magazine>();
        inventory.GetReachableItemsOfTypeNonAlloc(reachable);
        foreach (var mag in reachable)
        {
            if (mag != null && mag.Id != old.Id && mag.Count > 0
                && ItemManipulator.CheckMoveIgnoringTargetItem(mag, magazineSlot, inventory).Succeeded)
            {
                list.Add(mag);
            }
        }
#endif

        list.Sort((a, b) => b.Count.CompareTo(a.Count));
        return list;
    }

    private static GridItemAddress? FindBestSpace(Player player, Magazine magazine, ItemAddress? preferredAddress)
    {
        GridItemAddress? best = null;
        var bestArea = int.MaxValue;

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
            var grid = all.Current;
            if (grid == null)
            {
                continue;
            }

            var address = grid.FindLocationForItem(magazine);
            if (address == null)
            {
                continue;
            }

            if (preferredAddress != null && address.Equals(preferredAddress))
            {
                return address;
            }

            var area = address.Grid.GridWidth * address.Grid.GridHeight;
            if (best == null || area < bestArea)
            {
                best = address;
                bestArea = area;
            }
        }

        return best;
    }

    private static bool GameCanStartReload(Controller controller) =>
#if SPT5
        controller.CanStartReload(true);
#else
        controller.CanStartReload();
#endif

    private static ConfigEntry<bool>? ReadBoolSetting(Type settings, string name) =>
        (settings.GetProperty(name, StaticAny)?.GetValue(null)
            ?? settings.GetField(name, StaticAny)?.GetValue(null)) as ConfigEntry<bool>;

    private static Assembly? FindUiFixesAssembly()
    {
#if SPT5
        if (BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance?.Plugins.TryGetValue(PluginGuid, out var info) == true
            && info?.Instance != null)
        {
            return info.Instance.GetType().Assembly;
        }
#else
        if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(PluginGuid, out var info)
            && info?.Instance != null)
        {
            return info.Instance.GetType().Assembly;
        }
#endif
        return AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(assembly => assembly.GetName().Name == AssemblyName);
    }
}
