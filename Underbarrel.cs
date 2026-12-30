using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using LoadOp = EFT.Player.FirearmController.LauncherReload;

namespace ManualReloading;

/// <summary>
/// One reload of a launcher under the barrel that opens, like the M203. The game does all of it in one animation, which is
/// paused when it is open and again when the grenade is in. Launchers loaded from the front, like the GP-25, have nothing
/// to open and are left alone. While such a launcher is in use, its animator takes the place of the gun's.
/// </summary>
internal sealed class Underbarrel
{
    private const float BeforeGrenade = 0.03f;
    private const float SameKeysSeconds = 0.5f;

    private static readonly int ReloadState = Animator.StringToHash("Hands.RELOAD");

    /// <summary>Where to pause, from 0 to 1, by launcher template id. Null: it does not open.</summary>
    private static readonly Dictionary<string, (float Open, float Loaded)?> Known = new();

    private static Underbarrel? _current;

    private readonly LoadOp _op;
    private readonly Controller _controller;
    private readonly Animator _animator;
    private readonly AnimatorHold _hold;
    private readonly (float Open, float Loaded) _pauses;
    private readonly float _since = Time.time;
    private bool _waiting;
    private bool _inserting;
    private bool _closing;
    private bool _insertNext;
    private bool _closeNext;

    private Underbarrel(LoadOp op, Animator animator, (float Open, float Loaded) pauses)
    {
        _op = op;
        _controller = op.Controller;
        _animator = animator;
        _pauses = pauses;
        _hold = new AnimatorHold(op.FirearmsAnimator.Animator);
    }

    public static bool AnyOpen => _current != null;

    public static bool Owns(IntPtr operation) => _current != null && _current._op.Pointer == operation;

    public static void Begin(LoadOp op)
    {
        Leave();
        if (Plugin.Enabled.Value && Plugin.ManualUnderbarrel.Value && op.Player.IsYourPlayer
            && Guns.UnityAnimator(op.Controller) is { } animator && Pauses(op.Controller, animator) is { } pauses)
        {
            _current = new Underbarrel(op, animator, pauses);
        }
    }

    private static (float Open, float Loaded)? Pauses(Controller controller, Animator animator)
    {
        var id = controller.UnderbarrelWeapon?.StringTemplateId;
        if (id == null || !animator.isInitialized)
        {
            return null;
        }

        if (!Known.TryGetValue(id, out var pauses))
        {
            Known[id] = pauses = Read(animator);
            Plugin.LogSource.LogInfo($"Launcher {id} read from its animations: {pauses?.ToString() ?? "does not open"}");
        }

        return pauses;
    }

    private static (float Open, float Loaded)? Read(Animator animator)
    {
        if (!animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, ReloadState))
        {
            return null;
        }

        var opens = GunEvents.SoundTime(animator, ReloadState, "TubeOpen", "BarrelOpen");
        var closes = GunEvents.SoundTime(animator, ReloadState, "TubeClose", "BarrelClose");
        var ejects = GunEvents.TimeOf(animator, ReloadState, "ShellEject");
        var shown = GunEvents.TimeOf(animator, ReloadState, "MagShow");
        var taken = GunEvents.SoundTime(animator, ReloadState, "MagPullOut");
        var inserted = Math.Max(GunEvents.TimeOf(animator, ReloadState, "MagIn"), GunEvents.SoundTime(animator, ReloadState, "GrenadeIn", "AmmoIn"));
        var counts = GunEvents.TimeOf(animator, ReloadState, "AddAmmoInChamber");

        var open = (taken > 0f ? Math.Min(taken, shown) : shown) - BeforeGrenade;
        var loaded = (inserted + closes) / 2f;
        return opens > 0f && open > opens && open > ejects && inserted > open && closes > inserted && counts > loaded ? (open, loaded) : null;
    }

    /// <summary>Returns true if the game must not handle this key.</summary>
    public static bool Handle(Controller controller, FirearmHandsInputTranslator translator, ECommand command)
    {
        if (_current == null || _current._controller != controller)
        {
            // An empty launcher opens with this key too. A loaded one is left to the game, which takes the grenade out.
            if (command != ECommand.UnloadMagazine || !Plugin.Enabled.Value || !Plugin.ManualUnderbarrel.Value
                || controller.UnderbarrelWeapon?.Chamber?.ContainedItem != null || Guns.UnityAnimator(controller) is not { } animator
                || Pauses(controller, animator) == null)
            {
                return false;
            }

            Keys.Press(translator, ECommand.ReloadWeapon);
            return true;
        }

        _current.Press(command);
        return true;
    }

    private void Press(ECommand command)
    {
        if (command == ECommand.ChamberUnload)
        {
            Close();
        }
        else if (_waiting && !_inserting)
        {
            Insert();
        }
        else if (command == ECommand.ToggleShooting)
        {
            // only counts when it is open
        }
        else if (_inserting)
        {
            if (Keys.EveryStep && command != ECommand.UnloadMagazine)
            {
                Close();
            }
        }
        else if (command != ECommand.UnloadMagazine && Plugin.RememberPress.Value
            && (Keys.Sending || Time.time - _since >= SameKeysSeconds)) // letting go of Alt+R can count as pressing reload
        {
            _insertNext = true;
        }
    }

    private void Insert()
    {
        _waiting = false;
        _inserting = true;
        _hold.Release();
    }

    private void Close()
    {
        if (_waiting && _inserting)
        {
            _waiting = false;
            _closing = true;
            _hold.Release();
        }
        else if (_inserting && Plugin.RememberPress.Value)
        {
            _closeNext = true;
        }
    }

    /// <summary>The rack key closes it. Returns true if the press was meant for that.</summary>
    public static bool RackCloses(Controller controller)
    {
        if (_current == null || _current._controller != controller)
        {
            return false;
        }

        _current.Close();
        return true;
    }

    /// <summary>Lets the game finish the reload on its own.</summary>
    public static void Leave()
    {
        _current?._hold.Release();
        _current = null;
    }

    public static void TickCurrent()
    {
        try
        {
            _current?.Tick();
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Loading the launcher by hand stopped, the game finishes it: {ex}");
            Leave();
        }
    }

    private void Tick()
    {
        var operation = _controller == null || _animator == null ? null : _controller.CurrentOperation;

        // Switching weapons waits until the grenade is in, so the rest of the reload plays first.
        if (operation == null || operation.Pointer != _op.Pointer || _op._onHideAction != null || _controller!.IsInInteraction())
        {
            Leave();
            return;
        }

        if (_waiting)
        {
            _hold.Hold();
            return;
        }

        var state = _animator!.GetCurrentAnimatorStateInfo(FirearmsAnimator.HANDS_LAYER_INDEX);
        if (_closing || state.fullPathHash != ReloadState
            || !_hold.Reached(_inserting ? _pauses.Loaded : _pauses.Open, state.normalizedTime, state.length))
        {
            return;
        }

        if (_inserting && _closeNext)
        {
            _closing = true;
        }
        else if (!_inserting && _insertNext)
        {
            _inserting = true;
        }
        else
        {
            _waiting = true;
            _hold.Hold();
        }
    }
}

/// <summary>Takes over when the player starts loading a launcher under the barrel.</summary>
public sealed class UnderbarrelStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LoadOp), nameof(LoadOp.Start),
        new[] { typeof(AmmoPack), typeof(Callback) });

    [PatchPostfix]
    private static void Postfix(LoadOp __instance)
    {
        try
        {
            Underbarrel.Begin(__instance);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not start loading the launcher by hand: {ex}");
        }
    }
}
