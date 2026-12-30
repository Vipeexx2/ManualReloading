using System.Reflection;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using HarmonyLib;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using FireOp = EFT.Player.FirearmController.FireCylinderMagOperation;
using FireOpBase = EFT.Player.FirearmController.FireOperationBase;
using Idling = EFT.Player.FirearmController.Idling;
using Spawn = EFT.Player.FirearmController.SpawnOperation;

namespace ManualReloading;

/// <summary>
/// One single-action shot of the player's revolver, or a click on an empty one. The game plays FIRE or DRY FIRE and then
/// FIRE ARM, where the thumb cocks the hammer, and the shot only ends after that. This pauses in between until the player
/// cocks it. In double action the trigger does it and there is no such animation.
/// </summary>
internal sealed class Hammer
{
    // The last event of both, FireEnd, is at 0.90 and 0.80.
    private const float HoldTime = 0.96f;
    private const float BlendSeconds = 0.1f;

    private static readonly int CockState = Animator.StringToHash("Hands.FIRE ARM");
    private static readonly int FireState = Animator.StringToHash("Hands.FIRE");
    private static readonly int DryFireState = Animator.StringToHash("Hands.DRY FIRE");

    private static Hammer? _current;

    private readonly FireOp _op;
    private readonly Controller _controller;
    private readonly Animator _animator;
    private readonly string _key;
    private readonly AnimatorHold _hold;
    private bool _waiting = true;
    private bool _hiding;

    private Hammer(FireOp op, Animator animator)
    {
        _op = op;
        _controller = op.Controller;
        _animator = animator;
        _key = Uncocked.KeyOf(_controller);
        _hold = new AnimatorHold(op.FirearmsAnimator.Animator);
    }

    public static void Begin(FireOp op)
    {
        _current?._hold.Release();
        _current = null;
        if ((op._dryFire && !Plugin.HammerAfterEmpty.Value) || op.Weapon.FireMode.FireMode == Weapon.EFireMode.doubleaction
            || !Guns.IsRevolver(op.Controller) || Guns.UnityAnimator(op.Controller) is not { } animator
            || !animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, CockState))
        {
            return;
        }

        _current = new Hammer(op, animator);
        Uncocked.Remove(_current._key);
    }

    public static bool Owns(IntPtr operation) => _current != null && _current._op.Pointer == operation;

    /// <summary>The hammer is down, so nothing else can be done with this gun.</summary>
    public static bool Locks(Controller controller) =>
        (_current != null && _current._controller == controller) || Uncocked.Contains(controller);

    public static void Hide(IntPtr operation)
    {
        if (Owns(operation))
        {
            _current!._hiding = true;
        }
    }

    /// <summary>Returns true if the game must not handle this key.</summary>
    public static bool Handle(FirearmHandsInputTranslator translator, ECommand command)
    {
        if (_current == null && !Uncocked.Any)
        {
            return false;
        }

        var controller = translator._player?.HandsController?.TryCast<Controller>();
        if (controller == null || controller._player?.IsYourPlayer != true || !Locks(controller))
        {
            return false;
        }

        switch (command)
        {
            case ECommand.ToggleShooting:
                return true;

            // With Ctrl or Alt held the game turns the reload key into one of the other two.
            case ECommand.ReloadWeapon:
            case ECommand.QuickReloadWeapon:
            case ECommand.UnloadMagazine:
            case ECommand.ChamberUnload:
                Cock(controller);
                return true;
            default:
                return _current == null && Uncocked.Blocks(controller, command);
        }
    }

    /// <summary>Returns true if the hammer of this gun is down.</summary>
    public static bool Cock(Controller controller)
    {
        if (_current != null && _current._controller == controller)
        {
            if (_current._waiting && _current._op._isShotFired)
            {
                _current.GoOn();
            }

            return true;
        }

        if (!Uncocked.Contains(controller))
        {
            return false;
        }

        Uncocked.Cock(controller);
        return true;
    }

    /// <summary>Lets the animation run on into cocking the hammer.</summary>
    private void GoOn()
    {
        _waiting = false;
        _hold.Release();
    }

    /// <summary>The feature was turned off.</summary>
    public static void Leave()
    {
        _current?.GoOn();
        _current = null;
        Uncocked.Clear();
    }

    public static void TickCurrent()
    {
        var shot = _current;
        try
        {
            shot?.Tick();
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Manual cocking stopped, the game does it normally: {ex}");
            _current = null;
            shot!._hold.Release();
        }

        Uncocked.Tick();
    }

    private void Tick()
    {
        if (_controller == null || _animator == null)
        {
            // Gone from the hands without being put away, for example when the hideout closes for a raid.
            _current = null;
            _hold.Release();
            if (_waiting)
            {
                Uncocked.Add(_key);
            }

            return;
        }

        var current = _controller.CurrentOperation;
        if (current == null || current.Pointer != _op.Pointer)
        {
            _current = null;
            _hold.Release();

            // Jams go to their own operation and are left to the game.
            if (_waiting && current?.TryCast<Idling>() != null)
            {
                Uncocked.Add(_key);
                Uncocked.ShowDown(_controller);
            }

            return;
        }

        if (!_waiting || !_op._isShotFired)
        {
            return;
        }

        var state = _animator.GetCurrentAnimatorStateInfo(FirearmsAnimator.HANDS_LAYER_INDEX);
        var cocking = state.fullPathHash == CockState; // a long frame went past the pause
        if (!cocking && state.fullPathHash != FireState && state.fullPathHash != DryFireState)
        {
            return;
        }

        var leaving = (_hiding && _op._plannedAction != null) || _op._openInventory;
        if (!leaving && _op._plannedAction != null)
        {
            GoOn();
        }
        else if (!cocking && !_hold.Reached(HoldTime, state.normalizedTime, state.length))
        {
            _hold.Release();
        }
        else if (leaving)
        {
            LeaveUncocked();
        }
        else
        {
            _hold.Hold();
        }
    }

    /// <summary>
    /// Both wait for the shot to end, so end it here. The game's own FastForward would forget the weapon switch.
    /// </summary>
    private void LeaveUncocked()
    {
        Uncocked.Add(_key);
        _current = null;
        GoOn();
        GunEvents.Drop(_animator, CockState);
        _animator.CrossFadeInFixedTime(Guns.IdleState(_controller), BlendSeconds, FirearmsAnimator.HANDS_LAYER_INDEX, 0f);
        _op.OnIdleStartEvent();
        Uncocked.ShowDown(_controller);
    }

    /// <summary>Revolvers that were left with the hammer down after a shot.</summary>
    internal static class Uncocked
    {
        private const float GiveUpSeconds = 5f;

        private static readonly HashSet<string> Weapons = new();

        // The one that is being cocked.
        private static Controller? _cocking;
        private static string _cockingKey = "";
        private static bool _playing;
        private static bool _seen;
        private static float _elapsed;

        // The one in hand that has to show its hammer down.
        private static Controller? _down;

        public static bool Any => Weapons.Count > 0;

        public static void Add(string key) => Weapons.Add(key);

        public static void Remove(string key)
        {
            Weapons.Remove(key);
            _down = null;
        }

        public static void Clear()
        {
            Weapons.Clear();
            _down = null;
            _cocking = null;
            _playing = false;
        }

        public static bool Contains(Controller controller) =>
            Weapons.Count > 0 && controller._player?.IsYourPlayer == true && Weapons.Contains(KeyOf(controller));

        /// <summary>Starts from Tick, as soon as the gun is fully drawn.</summary>
        public static void Cock(Controller controller)
        {
            if (!_playing)
            {
                _cocking = controller;
                _cockingKey = KeyOf(controller);
            }
        }

        public static bool Blocks(Controller controller, ECommand command)
        {
            if (command == ECommand.ChangeWeaponMode && !_playing)
            {
                Remove(KeyOf(controller)); // double action needs no cocking, and going back to single cocks it
                return false;
            }

            return _playing && command is ECommand.ChangeWeaponMode or ECommand.CheckChamber or ECommand.CheckAmmo
                or ECommand.CheckFireMode or ECommand.ExamineWeapon or ECommand.FoldStock;
        }

        /// <summary>
        /// The id of the gun the player really owns. In the hideout the player holds copies with new ids, made again on
        /// every visit, so look up the original in the same equipment slot.
        /// </summary>
        public static string KeyOf(Controller controller)
        {
            var weapon = controller.Item;
            var hideoutPlayer = controller._player?.TryCast<HideoutPlayer>();
            var slotId = hideoutPlayer == null ? null : weapon.Parent?.Container?.ID;
            var slots = hideoutPlayer?.OriginalInventory?.Inventory?.Equipment?.Slots;
            if (slotId != null && slots != null)
            {
                foreach (var slot in slots)
                {
                    var original = slot?.ID == slotId ? slot.ContainedItem : null;
                    if (original != null && original.StringTemplateId == weapon.StringTemplateId)
                    {
                        return original.Id;
                    }
                }
            }

            return weapon.Id;
        }

        /// <summary>
        /// Shows the hammer down until it is cocked. Drawing the gun sends an event that cocks it, so once is not enough.
        /// </summary>
        public static void ShowDown(Controller controller) => _down = controller;

        public static void Tick()
        {
            try
            {
                if (!ReferenceEquals(_cocking, null))
                {
                    Step();
                }

                if (!ReferenceEquals(_down, null))
                {
                    KeepDown();
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogError($"Could not cock the revolver, it is ready to fire again: {ex}");
                Finish();
            }
        }

        private static void KeepDown()
        {
            if (_down == null)
            {
                _down = null; // put away
                return;
            }

            var hands = _down.FirearmsAnimator;
            if (hands != null && AnimationControllerParametersTable.GetBoolArmed(hands.Animator))
            {
                hands.SetHammerArmed(false);
            }
        }

        private static void Step()
        {
            var controller = _cocking;
            var animator = controller == null ? null : Guns.UnityAnimator(controller);
            var idle = animator != null && controller!.CurrentOperation?.TryCast<Idling>() != null;
            var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
            if (!_playing && controller != null)
            {
                if (idle && !animator!.HasState(layer, CockState))
                {
                    Finish();
                }
                else if (idle)
                {
                    _down = null;
                    _playing = true;
                    _seen = false;
                    _elapsed = 0f;
                    animator!.CrossFadeInFixedTime(CockState, BlendSeconds, layer, 0f);
                }

                return;
            }

            if (!idle)
            {
                // Put away or interrupted, so it has to be cocked again.
                if (_playing && controller != null)
                {
                    ShowDown(controller);
                }

                _cocking = null;
                _playing = false;
                return;
            }

            _elapsed += Time.deltaTime;
            if (animator!.GetCurrentAnimatorStateInfo(layer).fullPathHash == CockState)
            {
                _seen = true;
            }
            else if (_seen || _elapsed > GiveUpSeconds)
            {
                Finish();
            }
        }

        private static void Finish()
        {
            Remove(_cockingKey);
            _cocking = null;
            _playing = false;
        }
    }
}

/// <summary>Leaves the hammer down after the player fires a revolver.</summary>
public sealed class HammerShotPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FireOp), nameof(FireOp.Start), Type.EmptyTypes);

    [PatchPostfix]
    private static void Postfix(FireOp __instance)
    {
        try
        {
            if (Plugin.ManualHammer.Value && __instance.Player.IsYourPlayer)
            {
                Hammer.Begin(__instance);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not hold the hammer: {ex}");
        }
    }
}

/// <summary>Putting the revolver away must not cock it.</summary>
public sealed class HammerHidePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FireOpBase), nameof(FireOpBase.HideWeapon));

    [PatchPostfix]
    private static void Postfix(FireOpBase __instance) => Hammer.Hide(__instance.Pointer);
}

/// <summary>Drawing a revolver that was put away uncocked.</summary>
public sealed class HammerDrawPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Spawn), nameof(Spawn.Start), new[] { typeof(GameAction) });

    [PatchPostfix]
    private static void Postfix(Spawn __instance)
    {
        try
        {
            if (Hammer.Uncocked.Contains(__instance.Controller))
            {
                Hammer.Uncocked.ShowDown(__instance.Controller);
                __instance.FirearmsAnimator.SetHammerArmed(false);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not draw the revolver uncocked: {ex}");
        }
    }
}

/// <summary>No reload until the hammer is cocked.</summary>
public sealed class HammerReloadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Controller), nameof(Controller.CanStartReload));

    [PatchPostfix]
    private static void Postfix(Controller __instance, ref bool __result) => __result = __result && !Hammer.Locks(__instance);
}

/// <summary>Same for dragging ammo or parts in the inventory. Moving the gun itself stays possible.</summary>
public sealed class HammerPartsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Controller), nameof(Controller.CanExecute));

    [PatchPostfix]
    private static void Postfix(Controller __instance, IInventoryOperation operation, ref bool __result)
    {
        if (!__result || !Hammer.Locks(__instance) || !__instance.HasPartOfWeapon(operation))
        {
            return;
        }

        var item = (operation as Il2CppObjectBase)?.TryCast<IOneItemOperation>()?.Item1;
        if (item != null && item.Id != __instance.Item.Id)
        {
            __result = false;
        }
    }
}

#if SPT5 // SPT 4.1.7 has no such limit
/// <summary>
/// An open gun may stay open for as long as the player likes. All operations share one native body for this method, so
/// patch the base version, which fits every caller.
/// </summary>
public sealed class OperationDurationPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player.ObjectInHandsOperation), "GetMaxOperationDuration");

    [PatchPostfix]
    private static void Postfix(Player.ObjectInHandsOperation __instance, ref double __result)
    {
        if (Cylinder.Owns(__instance.Pointer) || Hammer.Owns(__instance.Pointer) || Step.Owns(__instance.Pointer)
            || Underbarrel.Owns(__instance.Pointer))
        {
            __result = 1e9;
        }
    }
}
#endif
