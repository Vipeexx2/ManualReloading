using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using Controller = EFT.Player.FirearmController;
using Idling = EFT.Player.FirearmController.Idling;
using InsertMag = EFT.Player.FirearmController.InsertMagOperation;
using InsertMagResult = EFT.Player.FirearmController.InsertMagResult;
using PullOutMag = EFT.Player.FirearmController.PullOutMagOperation;
using UtilityOperation = EFT.Player.FirearmController.UtilityOperation;
using ReloadMag = EFT.Player.FirearmController.ReloadExternalMagOperation;
using ReloadMagResult = EFT.Player.FirearmController.ReloadExternalMagResult;
using Rechamber = EFT.Player.FirearmController.RechamberOperation;
using Spawn = EFT.Player.FirearmController.SpawnOperation;

namespace ManualReloading;

/// <summary>Turns the reload key into the next step of the reload. Follows the player's key binds.</summary>
public sealed class InputPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FirearmHandsInputTranslator), nameof(FirearmHandsInputTranslator.TranslateCommand));

    /// <summary>StepInputPatch already had this command and let it through to the game.</summary>
    internal static bool Done { get; set; }

    /// <summary>The game is about to reload this break-action gun.</summary>
    private static Controller? _opening;

    [PatchPrefix]
    [HarmonyPriority(Priority.Low)] // ManualBolties decides first
    private static bool Prefix(FirearmHandsInputTranslator __instance, ECommand command,
        ref InputNode.ETranslateResult __result, bool __runOriginal)
    {
        if (!__runOriginal || command is not (ECommand.ToggleShooting or ECommand.ReloadWeapon
            or ECommand.QuickReloadWeapon or ECommand.UnloadMagazine or ECommand.ChamberUnload) || Done)
        {
            return true;
        }

        return Run(__instance, command, ref __result);
    }

    internal static bool Run(FirearmHandsInputTranslator translator, ECommand command, ref InputNode.ETranslateResult result)
    {
        try
        {
            if (Handle(translator, command))
            {
                result = InputNode.ETranslateResult.Ignore;
                return false;
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not handle {command}: {ex}");
        }

        return true;
    }

    [PatchPostfix]
    private static void Postfix()
    {
        Magazines.OnlyRounds = false;
        if (_opening is { } opening)
        {
            _opening = null;
            Step.BeginBreakAction(opening);
        }

        if (Magazines.Key == null)
        {
            return;
        }

        Magazines.Key = null;
        Magazines.Quick = false;

        // Still waiting after the reload key: there was no magazine to put in.
        if (Step.Current is { WaitsForMagazine: true } or { CoverOpened: true } && Step.Current is { } step)
        {
            step.GoOn();
        }
    }

    private static bool Handle(FirearmHandsInputTranslator translator, ECommand command)
    {
        var controller = translator._player?.HandsController?.TryCast<Controller>();
        if (controller == null)
        {
            return false;
        }

        if (controller.IsInLauncherMode())
        {
            return Underbarrel.Handle(controller, translator, command);
        }

        var cylinder = Cylinder.Is(controller);
        if (command == ECommand.ToggleShooting)
        {
            return (cylinder && Cylinder.IsOpen(controller) && Cylinder.Handle(controller, translator, command)) || Cylinder.BlocksTrigger(controller) || (Step.IsActive(controller) && Step.Current!.Click(translator)) || Step.BlocksTrigger(controller);
        }

        if (Guns.LoadsByRound(controller))
        {
            return HandleFirstRound(controller, command);
        }

        var breakAction = BreakAction.Is(controller);
        if (!Guns.Handles(controller) && !breakAction && !cylinder)
        {
            return false;
        }

        if (command == ECommand.ReloadWeapon && !Keys.Sending && Hold.Swallows())
        {
            return true;
        }

        if (cylinder)
        {
            return Cylinder.Handle(controller, translator, command);
        }

        // A key of the player's own choice replaces the game's.
        if (!Keys.Sending && (command switch
            {
                ECommand.ReloadWeapon => Keys.InsertReplacesReload,
                ECommand.UnloadMagazine => Keys.UnloadReplacesGame,
                _ => false,
            }))
        {
            return true;
        }

        if (breakAction)
        {
            return HandleBreakAction(controller, translator, command);
        }

        if (Step.IsActive(controller) && Step.Current!.Waiting)
        {
            return HandleWaiting(controller, translator, command);
        }

        if (Step.IsActive(controller))
        {
            if (command == ECommand.ChamberUnload)
            {
                Step.Current!.RememberRack();
            }
            else if (command == ECommand.UnloadMagazine)
            {
                Step.Current!.RememberUnload(translator);
            }
            else if (command == ECommand.QuickReloadWeapon && Step.DropsBelt(controller, translator))
            {
                return true;
            }
            else
            {
                Step.Current!.Remember(translator);
            }

            return true;
        }

        if (command == ECommand.ReloadWeapon && ReloadsFromCheck(controller) && Magazines.MustDrop(controller))
        {
            // UI Fixes + MagCheckInterrupt can keep the magazine by swapping it with the next one on normal reload.
            if (TyfonCompat.SwapsMags)
            {
                return false;
            }

            translator.QuickReload();
            return true;
        }

        if (!CanReload(controller))
        {
            return false;
        }

        var weapon = controller.Item;
        if (command == ECommand.ChamberUnload)
        {
            return Plugin.ManualCocking.Value && Step.TryCock(controller);
        }

        var loaded = weapon.GetCurrentMagazine() != null;
        if (controller.CurrentOperation?.TryCast<Idling>() == null)
        {
            // In the middle of a shot the game would plan a whole reload.
            return command != ECommand.UnloadMagazine && loaded && Plugin.ManualMagazines.Value;
        }

        if (command == ECommand.UnloadMagazine)
        {
            if (!loaded)
            {
                return false;
            }

            if (Step.OpenCover(controller))
            {
                return true;
            }

            // With UI Fixes in-place retention on (either always, or when the rig has no free space),
            // pull the magazine out and wait for reload to perform the in-place swap instead of dropping it.
            if ((TyfonCompat.AlwaysSwapsMags || Magazines.MustDrop(controller)) && TyfonCompat.CanSwap(controller))
            {
                if (Plugin.KeepPose.Value && Step.BeginPendingSwap(controller))
                {
                    return true;
                }

                if (TyfonCompat.TrySwap(controller))
                {
                    return true;
                }
            }

            return Magazines.Unload(controller, translator);
        }

        var oneKey = Keys.EveryStep;
        if (Plugin.ManualCocking.Value && oneKey && Step.TryCock(controller))
        {
            return true;
        }

        if (!oneKey && loaded && Plugin.ManualMagazines.Value && command == ECommand.ReloadWeapon)
        {
            // The magazine has to come out first, which has its own key.
            Magazines.OnlyRounds = weapon.ReloadMode == Weapon.EReloadMode.ExternalMagazineWithInternalReloadSupport
                && weapon.GetCurrentMagazine().Count < weapon.GetCurrentMagazine().MaxCount;
            return !Magazines.OnlyRounds;
        }

        if (loaded && Step.OpenCover(controller))
        {
            if (command == ECommand.QuickReloadWeapon)
            {
                Step.DropsBelt(controller, translator);
            }

            return true;
        }

        if (loaded && Plugin.ManualMagazines.Value && command == ECommand.ReloadWeapon)
        {
            if ((TyfonCompat.AlwaysSwapsMags || Magazines.MustDrop(controller)) && TyfonCompat.CanSwap(controller))
            {
                if (Plugin.KeepPose.Value && Step.BeginPendingSwap(controller))
                {
                    return true;
                }

                if (TyfonCompat.TrySwap(controller))
                {
                    return true;
                }
            }

            if (Magazines.MustDrop(controller))
            {
                if (TyfonCompat.SwapsMags)
                {
                    Plugin.LogSource.LogInfo(
                        $"Keeping magazine in gun on reload: no rig space and in-place swap unavailable ({TyfonCompat.LastFailReason}).");
                    return true;
                }

                Magazines.DropAndReload(translator);
                return true;
            }
        }

        Magazines.Key = translator;
        Magazines.Quick = command == ECommand.QuickReloadWeapon;
        return false;
    }

    /// <summary>
    /// Until the first round is in the chamber, the keys that reload or empty it rack the gun. The game does not expect
    /// a reload in between, and this is also what they do after a shot with ManualShotguns and ManualBolties.
    /// </summary>
    private static bool HandleFirstRound(Controller controller, ECommand command)
    {
        if (command == ECommand.UnloadMagazine || !Plugin.ManualCocking.Value)
        {
            return false;
        }

        if (Step.IsActive(controller))
        {
            Step.Current!.RememberRack();
            return true;
        }

        return CanReload(controller) && Step.TryCock(controller);
    }

    /// <summary>The game does its normal reload, which then waits after opening and after inserting.</summary>
    private static bool HandleBreakAction(Controller controller, FirearmHandsInputTranslator translator, ECommand command)
    {
        if (Step.IsActive(controller))
        {
            if (command == ECommand.ChamberUnload)
            {
                Step.RackCloses(controller);
            }
            else
            {
                if (Step.Current!.Inserting && !BreakAction.ReloadCloses)
                {
                    return true;
                }

                if (Step.Current.Waiting)
                {
                    Step.Current.NextPart();
                }
                else if (command != ECommand.UnloadMagazine)
                {
                    Step.Current.Remember(translator);
                }
            }

            return true;
        }

        if (command == ECommand.UnloadMagazine)
        {
            Keys.Press(translator, ECommand.ReloadWeapon);
            return true;
        }

        if (command == ECommand.ReloadWeapon && controller.CurrentOperation?.TryCast<Idling>() != null)
        {
            _opening = controller;
        }

        return false;
    }

    private static bool HandleWaiting(Controller controller, FirearmHandsInputTranslator translator, ECommand command)
    {
        if (Step.Current!.CoverOpened)
        {
            // The belt comes out next, with either key. A click closes the cover again.
            if (command is ECommand.UnloadMagazine or ECommand.ReloadWeapon)
            {
                if ((TyfonCompat.AlwaysSwapsMags || Magazines.MustDrop(controller)) && TyfonCompat.CanSwap(controller))
                {
                    if (Plugin.KeepPose.Value && Step.BeginPendingSwap(controller))
                    {
                        return true;
                    }

                    Step.ReleaseForSwap(controller);
                    if (TyfonCompat.TrySwap(controller))
                    {
                        return true;
                    }
                }

                Magazines.Unload(controller, translator);
                return true;
            }

            if (command == ECommand.QuickReloadWeapon)
            {
                Step.DropsBelt(controller, translator);
                return true;
            }

            return true;
        }

        if (Step.Current.WaitsToClose)
        {
            if (command is ECommand.ReloadWeapon or ECommand.QuickReloadWeapon or ECommand.ChamberUnload)
            {
                Step.Current.CloseCover();
            }

            return true; // everything else has to wait until it is closed
        }

        if (command == ECommand.UnloadMagazine)
        {
            Step.Current!.GoOn();
            return true;
        }

        if (command == ECommand.ChamberUnload || !CanReload(controller))
        {
            return true;
        }

        if (command == ECommand.QuickReloadWeapon)
        {
            Keys.Press(translator, ECommand.ReloadWeapon); // there is nothing in the gun to drop
            return true;
        }

        if (Step.Current!.IsPendingSwap)
        {
            if (!Step.CompletePendingSwap(controller))
            {
                Step.Current?.GoOn();
            }

            return true;
        }

        Magazines.Key = translator;
        return false;
    }

    /// <summary>
    /// The magazine is in the hand for a check, and the mod Magazine Check Interrupt lets a reload start from there. That
    /// goes its own way: the old magazine is already out, so the reload key puts the next one in. In the normal game a
    /// check never lets a reload start.
    /// </summary>
    internal static bool ReloadsFromCheck(Controller controller) =>
        controller.CurrentOperation?.TryCast<UtilityOperation>() != null && GameCanReload(controller);

    internal static bool CanReload(Controller controller) =>
        controller.CurrentOperation?.TryCast<UtilityOperation>() == null && GameCanReload(controller);

    private static bool GameCanReload(Controller controller) =>
#if SPT5
        controller.CanStartReload(false);
#else
        controller.CanStartReload();
#endif
}

/// <summary>While the magazine is out the keys do the next step, before ManualBolties looks at them.</summary>
public sealed class StepInputPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FirearmHandsInputTranslator), nameof(FirearmHandsInputTranslator.TranslateCommand));

    [PatchPrefix]
    [HarmonyPriority(Priority.High)]
    private static bool Prefix(FirearmHandsInputTranslator __instance, ECommand command,
        ref InputNode.ETranslateResult __result, bool __runOriginal)
    {
        InputPatch.Done = false;
        Magazines.OnlyRounds = false;
        if (__runOriginal && Hammer.Handle(__instance, command))
        {
            __result = InputNode.ETranslateResult.Ignore;
            return false;
        }

        if (__runOriginal && Step.Current is { HandsFull: true } && command is ECommand.CheckAmmo or ECommand.CheckChamber
            or ECommand.ExamineWeapon or ECommand.CheckFireMode or ECommand.ChangeWeaponMode or ECommand.ForceAutoWeaponMode
            or ECommand.FoldStock && Step.IsActiveFor(__instance))
        {
            __result = InputNode.ETranslateResult.Ignore; // each of these would end the pause
            return false;
        }

        if (!__runOriginal || (Step.Current is not { OwnsKeys: true } && !Cylinder.AnyOpen && !Underbarrel.AnyOpen) || command is not (ECommand.ToggleShooting
            or ECommand.ReloadWeapon or ECommand.QuickReloadWeapon or ECommand.UnloadMagazine or ECommand.ChamberUnload))
        {
            return true;
        }

        var goOn = InputPatch.Run(__instance, command, ref __result);
        InputPatch.Done = goOn;
        return goOn;
    }
}

/// <summary>At this point the game has picked the next magazine. Only take out the old one.</summary>
public sealed class ReloadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Idling), nameof(Idling.ReloadMag));

    [PatchPrefix]
    private static bool Prefix(Idling __instance, ref Magazine __0, ItemAddress __1) => Run(__instance, ref __0, __1 == null);

    internal static bool Run(Idling operation, ref Magazine next, bool drop)
    {
        if (Magazines.OnlyRounds)
        {
            return false;
        }

        if (Magazines.Key == null || !Plugin.ManualMagazines.Value)
        {
            return true;
        }

        try
        {
            var controller = operation.Controller;
            if (!Guns.Handles(controller))
            {
                return true;
            }

            if (controller.Item.GetCurrentMagazine() == null)
            {
                next = Magazines.Choose(controller, next);
                return true;
            }

            if (drop && !Magazines.Quick && TyfonCompat.SwapsMags)
            {
                return false;
            }

            Magazines.TakeOut(controller, next, drop);
            return false;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not take out the magazine: {ex}");
            return true;
        }
    }
}

/// <summary>A quick reload drops the magazine instead of putting it away.</summary>
public sealed class QuickReloadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Idling), nameof(Idling.QuickReloadMag));

    [PatchPrefix]
    private static bool Prefix(Idling __instance, ref Magazine __0) => ReloadPatch.Run(__instance, ref __0, Magazines.Quick);
}

/// <summary>
/// Step 2 of a two-step UI Fixes in-place swap runs ItemManipulator.Swap, whose internal PullOutMagOperation
/// would otherwise replay the pull-out animation that already finished in Step 1.
/// </summary>
public sealed class SkipPullOutForSwapPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(PullOutMag), nameof(PullOutMag.Start),
            new[] { typeof(Magazine), typeof(Slot), typeof(Callback) });

    [PatchPrefix]
    private static bool Prefix(PullOutMag __instance, Magazine __0, Slot __1, Callback __2)
    {
        if (!TyfonCompat.ConsumeSkipPullOut(__instance.Controller, __0))
        {
            return true;
        }

        __instance._from = __1;
        __instance._callback = __2;
        __instance._isMagPulledOut = true;
        __instance._isMagPutToRig = true;
        __instance.State = Player.EOperationState.Finished;
        __instance.Controller.InitiateOperation<Idling>().Start();
        __2?.Succeed();
        return false;
    }
}

/// <summary>A new magazine goes in with the reload key. Leaves the chamber empty.</summary>
public sealed class MagazineInPatch : ModulePatch
{
    private static readonly FieldAccess<ReloadMagResult, IItemOperationResult> NewRound = new("PopNewAmmoResult");

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ReloadMag), nameof(ReloadMag.Start),
        new[] { typeof(ReloadMagResult), typeof(Callback) });

    [PatchPrefix]
    private static void Prefix(ReloadMag __instance, ReloadMagResult __0, out bool __state)
    {
        __state = false;
        try
        {
            var controller = __instance.Controller;
            if (!Uncocked.Wanted(controller, __0.PopNewAmmoResult != null))
            {
                return;
            }

            if (controller.Item.HasChambers)
            {
                if (!Guns.ReturnRound(controller.Item))
                {
                    return;
                }

                NewRound.Clear(__0);
            }

            __state = true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not keep the chamber empty: {ex}");
        }
    }

    [PatchPostfix]
    private static void Postfix(ReloadMag __instance, ReloadMagResult __0, bool __state)
    {
        var controller = __instance.Controller;
        Step.InsertFromHere(controller);

        // A loaded gun has to react to the keys in the same way, or that would tell the two apart.
        var loaded = !__state && Plugin.ManualCocking.Value && Guns.Handles(controller)
            && controller.Item.ChamberAmmoCount > 0 && __0.PopNewAmmoResult == null;
        if (__state || loaded || Cover.For(controller) != null)
        {
            Step.Begin(StepKind.MagazineIn, controller, pretendLoaded: __state);
        }
    }
}

/// <summary>The same for a magazine dragged into the gun in the inventory.</summary>
public sealed class MagazineDraggedInPatch : ModulePatch
{
    private static readonly FieldAccess<InsertMagResult, int> AmmoCount = new("MagazineAmmoCount");

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InsertMag), nameof(InsertMag.Start),
        new[] { typeof(InsertMagResult), typeof(Callback) });

    [PatchPrefix]
    private static void Prefix(InsertMag __instance, InsertMagResult __0, out bool __state)
    {
        __state = false;
        try
        {
            var controller = __instance.Controller;
            if (Step.StartingCock || !Uncocked.Wanted(controller, __0.HasNewAmmo))
            {
                return;
            }

            if (controller.Item.HasChambers)
            {
                if (!Guns.ReturnRound(controller.Item))
                {
                    return;
                }

                __0._addNewAmmoResult = null;
                AmmoCount.Set(__0, __0.Magazine.Count);
            }

            __state = true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not keep the chamber empty: {ex}");
        }
    }

    [PatchPostfix]
    private static void Postfix(InsertMag __instance, InsertMagResult __0, bool __state)
    {
        var controller = __instance.Controller;
        if (!Step.StartingCock && Step.Current is { WaitsForMagazine: true } && Step.IsActive(controller))
        {
            controller.FirearmsAnimator.ResetInsertMagInInventoryMode();
            Step.InsertFromHere(controller); // the cover is still open
        }

        if (!Step.StartingCock)
        {
            var loaded = !__state && Plugin.ManualCocking.Value && Guns.Handles(controller)
                && controller.Item.ChamberAmmoCount > 0 && __0 is { HasNewAmmo: false };
            if (__state || loaded)
            {
                Step.Begin(StepKind.MagazineIn, controller, pretendLoaded: __state);
            }
        }
    }
}

/// <summary>Drawing a gun with an empty chamber, such as at the start of a raid, normally cocks it.</summary>
public sealed class DrawPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Spawn), nameof(Spawn.Start), new[] { typeof(GameAction) });

    /// <summary>A gun that was picked up just now and drawn right away.</summary>
    [PatchPrefix]
    private static void Prefix()
    {
        Looted.EmptyWaiting();
        Unfinished.Tick(drawing: true);
    }

    // Before ManualShotguns and ManualBolties, which would leave the round in the chamber. They do nothing without one.
    [PatchPostfix]
    [HarmonyPriority(Priority.High)]
    private static void Postfix(Spawn __instance)
    {
        try
        {
            var controller = __instance.Controller;
            var weapon = controller.Item;
            if (!Plugin.ManualDraw.Value || !Uncocked.Wanted(controller, __instance._ammoFromMagToChamber != null))
            {
                return;
            }

            if (weapon.HasChambers)
            {
                if (!Guns.ReturnRound(weapon))
                {
                    return;
                }

                __instance._ammoFromMagToChamber = null;
                controller.FirearmsAnimator.SetAmmoOnMag(weapon.GetCurrentMagazineCount());
            }

            Step.Begin(StepKind.Draw, controller, pretendLoaded: true);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not keep the gun uncocked while drawing: {ex}");
        }
    }
}

/// <summary>Taking out or inserting a magazine never cocks an open-bolt gun.</summary>
public sealed class CockedPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Controller), nameof(Controller.IEventsConsumerOnArm));

    [PatchPrefix]
    private static bool Prefix(Controller __instance) => !Step.KeepsUncocked(__instance);
}

/// <summary>
/// The racking animation also ejects a round, and then the game decides whether the bolt stays back. Inserting a magazine
/// does not decide that, so the bolt would always lock.
/// </summary>
public sealed class BoltStaysBackPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Controller), nameof(Controller.IEventsConsumerOnOnBoltCatch));

    [PatchPrefix]
    private static bool Prefix(Controller __instance) => !Step.KeepsBoltFree(__instance);
}

/// <summary>Racking a loaded gun, which the game does itself. Has to look and feel the same as racking an empty one.</summary>
public sealed class RechamberPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Rechamber), nameof(Rechamber.Start),
        new[] { typeof(Ammo), typeof(Callback) });

    [PatchPrefix]
    private static void Prefix(Rechamber __instance) => Step.KeepAim(__instance.Controller);

    [PatchPostfix]
    private static void Postfix(Rechamber __instance) => Step.RackedByGame(__instance.Controller);
}

/// <summary>Whatever the frame rate, the old round leaves the chamber before the next one goes in.</summary>
public sealed class RoundInPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Controller), nameof(Controller.IEventsConsumerOnAddAmmoInChamber));

    [PatchPrefix]
    private static void Prefix(Controller __instance) => Step.ThrowOutRound(__instance);
}

/// <summary>Aiming works while racking.</summary>
public sealed class AimPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Controller), nameof(Controller.SetAim), new[] { typeof(bool) });

    [PatchPrefix]
    private static bool Prefix(Controller __instance, bool __0) => !Step.HandleAim(__instance, __0);
}

/// <summary>The cover opens in the same animation that takes the belt out, and the belt is heard before the pause.</summary>
public sealed class BeltSoundPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.SoundEventHandler));

    [PatchPrefix]
    private static bool Prefix(BaseSoundPlayer __instance, string __0) => !Step.KeepsSound(__instance, __0);
}

internal static class Uncocked
{
    /// <summary>The game is about to cock this gun by itself, and the player wants to do that by hand.</summary>
    public static bool Wanted(Controller controller, bool roundMoved) =>
        Plugin.ManualCocking.Value && Guns.Racks(controller)
        && (controller.Item.HasChambers ? roundMoved : Guns.NeedsCocking(controller.Item))
        && CockAnimation.For(controller) is not { Exists: false };
}

/// <summary>Sets what is read-only in SPT 4.1.7. In SPT 5 the same things are properties.</summary>
internal sealed class FieldAccess<TOwner, TValue>(string name) where TOwner : class
{
#if SPT5
    private readonly PropertyInfo _member = AccessTools.Property(typeof(TOwner), name)
        ?? throw new MissingMemberException(typeof(TOwner).Name, name);
#else
    private readonly FieldInfo _member = AccessTools.Field(typeof(TOwner), name)
        ?? throw new MissingMemberException(typeof(TOwner).Name, name);
#endif

    public void Set(TOwner owner, TValue value) => _member.SetValue(owner, value);

    public void Clear(TOwner owner) => _member.SetValue(owner, null);
}
