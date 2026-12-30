using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using LoadOp = EFT.Player.FirearmController.ReloadCylinderMagOperation;

namespace ManualReloading;

/// <summary>
/// One reload of a revolver or a grenade launcher with a cylinder, like the M32. It opens, waits before every round, and
/// stays open until the player closes it. Normally the game loops RELOAD IN, one round each. An empty revolver in
/// practised hands instead gets all rounds in one animation, RELOAD_INSERT_FISTFUL, which is paused before each round.
/// </summary>
internal sealed class Cylinder
{
    // The hand takes the next round from 0.05 of the loop on, and the round counts at 0.23.
    private const float HoldTime = 0.05f;
    private const float HoldTimeInTransition = 0.12f;
    private const float EndBlendSeconds = 0.2f;
    private const float SameKeysSeconds = 0.5f;

    // A click counts this long before the hand is ready for the next round.
    private const float EarlySeconds = 0.25f;
    private const float LongestClosingSeconds = 3f;

    private static readonly int LoopState = Animator.StringToHash("Hands.RELOAD IN");
    private static readonly int EndState = Animator.StringToHash("Hands.RELOAD END");
    private static readonly int FistfulState = Animator.StringToHash("Hands.RELOAD_INSERT_FISTFUL");
    private static readonly int FistfulAbortState = Animator.StringToHash("Hands.RELOAD_INSERT_FISTFUL_ABORT");

    /// <summary>Where to pause before each round of a fistful, by weapon template id.</summary>
    private static readonly Dictionary<string, List<float>> FistfulHoldTimes = new();

    // The last one that was closed, until it is back in its normal position.
    private static Controller? _closing;
    private static float _closingUntil;

    private static Cylinder? _current;

    private readonly LoadOp _op;
    private readonly Controller _controller;
    private readonly Animator _animator;
    private readonly AnimatorHold _hold;
    private int _requested;
    private int _seenLoaded;
    private bool _stop;

    // The last round is in, but the cylinder stays open until the player closes it.
    private bool _heldOpen;

    private bool _finishingLoop;
    private bool _ready;
    private float _lastTime;
    private readonly float _since = Time.time;

    private Cylinder(LoadOp op, Animator animator)
    {
        _op = op;
        _controller = op.Controller;
        _animator = animator;
        _hold = new AnimatorHold(op.FirearmsAnimator.Animator);
    }

    public static bool Is(Controller controller)
    {
        if (!Plugin.ManualCylinder.Value || !Guns.HasCylinder(controller) || Guns.UnityAnimator(controller) is not { } animator)
        {
            return false;
        }

        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        return animator.HasState(layer, LoopState) && animator.HasState(layer, EndState);
    }

    public static void Begin(LoadOp op)
    {
        _current?._hold.Release();
        _current = Guns.UnityAnimator(op.Controller) is { } animator ? new Cylinder(op, animator) : null;
    }

    public static bool AnyOpen => _current != null;

    public static bool Owns(IntPtr operation) => _current != null && _current._op.Pointer == operation;

    public static bool IsOpen(Controller controller) => _current != null && _current._controller == controller;

    /// <summary>Returns true if the game must not handle this key.</summary>
    public static bool Handle(Controller controller, FirearmHandsInputTranslator translator, ECommand command)
    {
        if (!IsOpen(controller))
        {
            if (command == ECommand.UnloadMagazine)
            {
                Keys.PressNext(translator); // the game opens it with its normal reload
                return true;
            }

            return command == ECommand.ReloadWeapon && !Keys.EveryStep; // opening it has its own key
        }

        var open = _current!;
        if (command is ECommand.ChamberUnload or ECommand.UnloadMagazine)
        {
            open._stop = true;
        }
        else if (command == ECommand.ToggleShooting)
        {
            if (open.Ready || !Plugin.IgnoreExtraClicks.Value)
            {
                open.RequestRound();
            }
        }
        else if (command != ECommand.ReloadWeapon || (!Keys.Sending && Time.time - open._since < SameKeysSeconds))
        {
            // Letting go of the unload keys, such as Alt+R, can count as pressing reload.
        }
        else if (!Keys.EveryStep && !Keys.Sending)
        {
            open._stop = true;
        }
        else if (Keys.EveryStep && open.Ready && !open.HasMore)
        {
            open._stop = true;
        }
        else if (open.Ready || Plugin.RememberPress.Value)
        {
            open.RequestRound();
        }

        return true;
    }

    /// <summary>The key for loading is held down.</summary>
    public static void KeepLoading()
    {
        if (_current is { Ready: true } open)
        {
            open.RequestRound();
        }
    }

    /// <summary>The held key was let go: closes after the round that is going in.</summary>
    public static void LetGo()
    {
        if (_current is { } open)
        {
            open._stop = true;
        }
    }

    /// <summary>A click while it closes would cut off the end of the animation.</summary>
    public static bool BlocksTrigger(Controller controller)
    {
        if (ReferenceEquals(_closing, null))
        {
            return false;
        }

        if (_closing == controller && Time.time < _closingUntil && controller.CurrentOperation?.TryCast<Controller.Idling>() != null
            && !Guns.IsIdle(controller))
        {
            return true;
        }

        _closing = null;
        return false;
    }

    /// <summary>The rack key closes the cylinder. Returns true if the press was meant for that.</summary>
    public static bool RackCloses(Controller controller)
    {
        if (!IsOpen(controller))
        {
            return false;
        }

        _current!._stop = true;
        return true;
    }

    /// <summary>Every round asked for so far is in.</summary>
    private bool Ready => _ready && _requested <= _op.AmmoToLoadIntoMag;

    private bool HasMore => _requested < Math.Min(_op._ammoPack.AmmoCount, _op._freeCamorasIndexes.Count);

    /// <summary>One more round. At most one is queued behind the one going in.</summary>
    private void RequestRound()
    {
        if (!_stop && HasMore && _requested - _op.AmmoToLoadIntoMag <= 1)
        {
            _requested++;
        }
    }

    /// <summary>The game ends the reload by itself after this round if it is marked as aborted.</summary>
    public static void BeforeRoundFinished()
    {
        if (_current!._stop)
        {
            _current._op.ReloadAborted = true;
        }
    }

    /// <summary>After the last round the game closes the cylinder. Keeps it open until the player does that.</summary>
    public static void AfterRoundFinished()
    {
        var open = _current!;
        if (open._op._reloadEnded && !open._stop && !open._op.ReloadAborted && open._op._onHideAction == null)
        {
            open._heldOpen = true;
            open._op.FirearmsAnimator.SetCanReload(true);
        }
    }

    public static void TickCurrent()
    {
        var open = _current;
        if (open == null)
        {
            return;
        }

        try
        {
            open.Tick();
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Loading by hand stopped, the game finishes it: {ex}");
            Leave();
        }
    }

    /// <summary>Lets the game finish the reload on its own.</summary>
    public static void Leave()
    {
        var open = _current;
        _current = null;
        if (open == null)
        {
            return;
        }

        try
        {
            if (open._heldOpen)
            {
                open._op.FirearmsAnimator.SetCanReload(false);
            }
        }
        catch
        {
            // the gun is already gone
        }

        open._hold.Release();
    }

    private void Tick()
    {
        var operation = _controller == null || _animator == null ? null : _controller.CurrentOperation;
        if (operation == null || operation.Pointer != _op.Pointer)
        {
            _heldOpen = false; // this reload is over
            _closing = _controller;
            _closingUntil = Time.time + LongestClosingSeconds;
            Leave();
            return;
        }

        if (_op._reloadEnded && !_heldOpen)
        {
            _hold.Release();
            return;
        }

        // Opening the inventory or switching weapons, which both wait for the reload to end.
        _stop |= _op.ReloadAborted || _op._onHideAction != null;

        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        var blending = _animator!.IsInTransition(layer);
        var state = blending ? _animator.GetNextAnimatorStateInfo(layer) : _animator.GetCurrentAnimatorStateInfo(layer);
        var fistful = state.fullPathHash == FistfulState;
        if (!fistful && state.fullPathHash != LoopState)
        {
            _ready = false;
            _hold.Release();
            return;
        }

        // The round counts early in the loop, the hand needs the rest of it to push it in.
        var loaded = _op.AmmoToLoadIntoMag;
        var time = state.normalizedTime - Mathf.Floor(state.normalizedTime);
        bool here;
        if (fistful)
        {
            var holds = HoldTimes();
            here = loaded < holds.Count && _hold.Reached(holds[loaded], time, state.length);
            _ready = loaded < holds.Count && (holds[loaded] - time) * state.length <= EarlySeconds;
        }
        else
        {
            if (loaded != _seenLoaded)
            {
                _finishingLoop = true;
            }
            else if (time < _lastTime)
            {
                _finishingLoop = false;
            }

            here = !_finishingLoop && _hold.Reached(blending ? HoldTimeInTransition : HoldTime, time, state.length);
            _ready = !_finishingLoop;
        }

        _seenLoaded = loaded;
        _lastTime = time;
        _requested = Math.Max(_requested, loaded);
        if (!here || loaded < _requested)
        {
            _hold.Release();
        }
        else if (_stop)
        {
            Close(state.fullPathHash, loaded);
        }
        else
        {
            _hold.Hold();
        }
    }

    private void Close(int state, int loaded)
    {
        // After three rounds of a fistful the hand is empty, so there is nothing to put back.
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        var putBack = state == FistfulState && !_heldOpen && loaded != 3 && _animator.HasState(layer, FistfulAbortState);
        _hold.Release();
        _op.ReloadAborted = true;
        _op.FirearmsAnimator.SetMasteringReloadAborted(putBack);
        _op.EndReload();
        if (_heldOpen)
        {
            _heldOpen = false; // the reload had already ended, so that did nothing
            _op.FirearmsAnimator.SetCanReload(false);
        }

        // Closing ends the game's reload. The rest of this animation must not load or play anything.
        GunEvents.Drop(_animator, state);
        _animator.CrossFadeInFixedTime(putBack ? FistfulAbortState : EndState, EndBlendSeconds, layer, 0f);
    }

    /// <summary>Just before each round goes in, but after the previous one counted. The last one is after all of them.</summary>
    private List<float> HoldTimes()
    {
        var id = _controller.Item.StringTemplateId;
        if (FistfulHoldTimes.TryGetValue(id, out var holds))
        {
            return holds;
        }

        holds = new List<float>();
        var previous = 0f;
        foreach (var time in GunEvents.TimesOf(_animator, FistfulState, "AddAmmoInMag"))
        {
            holds.Add(Mathf.Max(previous + 0.02f, time - 0.12f));
            previous = time;
        }

        if (holds.Count > 0)
        {
            // After the last round. From 0.95 on the game closes the cylinder.
            holds.Add(Mathf.Min(previous + 0.02f, 0.93f));
        }

        FistfulHoldTimes[id] = holds; // also if there are none, reading is slow
        return holds;
    }
}

/// <summary>Takes over when the player starts loading a gun with a cylinder.</summary>
public sealed class CylinderStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LoadOp), nameof(LoadOp.Start),
        new[] { typeof(AmmoPack), typeof(Callback), typeof(bool) });

    [PatchPostfix]
    private static void Postfix(LoadOp __instance)
    {
        try
        {
            if (Cylinder.Is(__instance.Controller))
            {
                Cylinder.Begin(__instance);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not start loading by hand: {ex}");
        }
    }
}

public sealed class CylinderRoundPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LoadOp), nameof(LoadOp.AddAmmoToMag));

    [PatchPrefix]
    private static void Prefix(LoadOp __instance)
    {
        if (Cylinder.Owns(__instance.Pointer))
        {
            Cylinder.BeforeRoundFinished();
        }
    }

    [PatchPostfix]
    private static void Postfix(LoadOp __instance)
    {
        if (Cylinder.Owns(__instance.Pointer))
        {
            Cylinder.AfterRoundFinished();
        }
    }
}

/// <summary>Once the cylinder is closing, what is left of the loading animation must not count as another round.</summary>
public sealed class CylinderClosingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LoadOp), nameof(LoadOp.OnAddAmmoInChamber));

    [PatchPrefix]
    private static bool Prefix(LoadOp __instance) => !(Cylinder.Owns(__instance.Pointer) && __instance._reloadEnded);
}
