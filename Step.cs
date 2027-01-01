using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
using Idling = EFT.Player.FirearmController.Idling;
using InsertMag = EFT.Player.FirearmController.InsertMagOperation;
using InsertMagResult = EFT.Player.FirearmController.InsertMagResult;
using PullOutMag = EFT.Player.FirearmController.PullOutMagOperation;
using Rechamber = EFT.Player.FirearmController.RechamberOperation;
using ReloadBarrel = EFT.Player.FirearmController.ReloadSingleBarrelOperation;
using ReloadMag = EFT.Player.FirearmController.ReloadExternalMagOperation;

namespace ManualReloading;

internal enum StepKind
{
    OpenCover,
    MagazineOut,
    MagazineIn,
    Cock,
    Draw,
    BreakAction,
}

/// <summary>
/// The part of the reload that is playing. Each one is a normal action of the game that ends by itself. Only while one
/// plays is there anything to do per frame.
/// </summary>
internal sealed class Step
{
    private const float BlendSeconds = 0.1f;
    private const float LongBlendSeconds = 0.2f;
    private const float StartSeconds = 0.2f;
    private const float GiveUpSeconds = 1.5f;
    private const float SameKeysSeconds = 0.5f;
    private const float LongestSeconds = 20f;
    private const float LongestRackSeconds = 6f;
    private const float LeaveSeconds = 0.25f;

    private static readonly int ReloadStart = Animator.StringToHash("Hands.RELOAD START");
    private static readonly int ReloadStartEmpty = Animator.StringToHash("Hands.RELOAD START EMPTY");
    private static readonly int ReloadOutMag = Animator.StringToHash("Hands.RELOAD OUT MAG");
    private static readonly int MagazineOutTrigger = Animator.StringToHash("MagOutFromInv");
    private static readonly int ReloadIn = Animator.StringToHash("Hands.RELOAD IN");
    private static readonly int ReloadInMag = Animator.StringToHash("Hands.RELOAD IN MAG");
    private static readonly int ReloadInDrum = Animator.StringToHash("Hands.RELOAD IN DRUM");

    /// <summary>The animations in which the magazine leaves the gun.</summary>
    private static readonly HashSet<int> TakesOut = new[] { "RELOAD OUT", "RELOAD OUT MAG", "RELOAD OUT DRUM", "RELOAD OUT EMPTY", "RELOAD OUT PLUS ONE" }
        .Select(name => Animator.StringToHash("Hands." + name)).ToHashSet();

    private static readonly int ReloadEnd = Animator.StringToHash("Hands.RELOAD END");
    private static readonly int Drawing = Animator.StringToHash("Hands.OUT TO IDLE");
    private static readonly int CoverCloses = Animator.StringToHash("Hands.CLOSE COVER");
    private static readonly int ReloadOutPlusOne = Animator.StringToHash("Hands.RELOAD OUT PLUS ONE");
    private static readonly int ReloadStartCharge = Animator.StringToHash("Hands.RELOAD START CHARGE");
    private static readonly int ReloadTrigger = Animator.StringToHash("Reload");
    private static readonly int ReloadFastTrigger = Animator.StringToHash("ReloadFast");
    private static readonly int NewMagazineType = Animator.StringToHash("RelTypeNew");
    private static readonly int EmptyClick = Animator.StringToHash("Hands.DRY FIRE DISARMED");

    private readonly StepKind _kind;
    private readonly Controller _controller;
    private readonly Animator _animator;
    private readonly int _idle;
    private bool _skipRacking;
    private bool _pretendLoaded;
    private int _seen;
    private float _elapsed;
    private bool _moved;
    private bool _held;
    private bool _pushed;
    private int _endedFrames;
    private FirearmHandsInputTranslator? _next;
    private bool _rackNext;
    private readonly AnimatorHold _hold;
    private int _last;
    private int _continueWith;
    private bool _wentOn;
    private bool _aimed;
    private bool? _aimNext;
    private int _racking;
    private bool _nextUnloads;
    private bool _nextDrops;
    private bool _awaitsGame;
    private bool _coverDone;
    private bool _closedAgain;
    private bool _drops;
    private string? _beltSound;
    private bool _inserting;
    private bool _closeNext;
    private bool? _armedBefore;
    private float _leaveAt;
    private bool _pendingSwap;
    private Slot? _pendingSwapSlot;
    private bool _pendingSwapMagRemoved;
    private bool _pendingSwapRestored;
    private bool _swapInProgress;
    private float _swapStartedAt;
    private bool _swapCompleted;

    private Step(StepKind kind, Controller controller, Animator animator, bool pretendLoaded)
    {
        _kind = kind;
        _controller = controller;
        _animator = animator;
        _idle = Guns.IdleState(controller);
        _hold = new AnimatorHold(controller.FirearmsAnimator.Animator);
        // On open-bolt guns the bolt itself jumps back when the animator is told that they are cocked. So there the racking
        // is skipped when it is about to play. Only for drawing it is told so until the gun comes up.
        var openBolt = !controller.Item.HasChambers;
        _pretendLoaded = pretendLoaded && (!openBolt || kind == StepKind.Draw);
        _skipRacking = openBolt && !controller.Item.Armed && Plugin.ManualCocking.Value
            && kind is StepKind.OpenCover or StepKind.MagazineOut or StepKind.MagazineIn;
        Pretend();
    }

    public static Step? Current
    {
        get => _current;
        private set
        {
            _current?.RestorePendingSwap();
            _current?._hold.Release(); // the game uses the same model again for other guns
            _current = value;
        }
    }

    private static Step? _current;

    /// <summary>The mod itself is starting a magazine animation for cocking, which must not be treated as a new magazine.</summary>
    public static bool StartingCock { get; private set; }

    /// <param name="pretendLoaded">Shows the animator a cocked gun, so that it leaves out the cocking part.</param>
    public static void Begin(StepKind kind, Controller controller, bool pretendLoaded = false)
    {
        var animator = Guns.UnityAnimator(controller);
        var open = kind == StepKind.MagazineOut && Current is { CoverOpened: true } step && step._controller == controller ? step : null;
        Current = animator == null ? null : new Step(kind, controller, animator, pretendLoaded);
        if (Current != null && open != null)
        {
            // The same animation goes on, so nothing about it is decided again.
            Current._awaitsGame = true;
            Current._skipRacking = open._skipRacking;
            Current._seen = open._seen;
            Current._beltSound = open._beltSound;
        }
    }

    /// <summary>The belt can be heard coming out while only the cover opens. Returns true if that is kept for later.</summary>
    public static bool KeepsSound(BaseSoundPlayer player, string sound)
    {
        if (Current is not { _kind: StepKind.OpenCover } step || sound == null || !sound.Contains("BeltOut")
            || step._controller == null || step._controller._weaponSoundPlayer != player)
        {
            return false;
        }

        step._beltSound = sound;
        return true;
    }

    /// <summary>The cover of a belt-fed gun is open and the belt still in.</summary>
    public bool CoverOpened => Waiting && _kind == StepKind.OpenCover;

    /// <summary>The new belt or round is in and the gun still open.</summary>
    public bool WaitsToClose { get; private set; }

    /// <summary>
    /// Opens the cover without taking the belt out. For the game nothing happens yet, so this can be called off at any
    /// time. Returns false if this gun has no such step.
    /// </summary>
    /// <param name="again">It is just closing with the belt still in.</param>
    public static bool OpenCover(Controller controller, bool again = false)
    {
        if (Cover.For(controller) == null || controller.InventoryOpened
            || (again ? controller.CurrentOperation?.TryCast<Idling>() == null : !Guns.IsIdle(controller)))
        {
            return false;
        }

        if (again && Current != null)
        {
            GunEvents.Drop(Current._animator, Guns.StateOf(Current._animator));
        }

        if (controller.IsAiming)
        {
            controller.SetAim(false);
        }

        Begin(StepKind.OpenCover, controller);
        if (Current == null)
        {
            return false;
        }

        // The game itself cocks an open-bolt gun first, if that is not up to the player. Most do that at the end anyway,
        // and there the animation for taking out the belt after it does not stop for a missing one.
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        var cocks = !controller.Item.HasChambers && !controller.Item.Armed && !Current._skipRacking
            && Current._animator.HasState(layer, ReloadStartCharge) && !Current._animator.HasState(layer, ReloadOutPlusOne);
        Current._armedBefore = cocks ? null : controller.Item.Armed;
        Current._animator.CrossFadeInFixedTime(cocks ? ReloadStartCharge : ReloadStart, BlendSeconds, layer, 0f);
        return true;
    }

    /// <summary>
    /// The quick reload key: the belt is dropped as soon as the cover is open. Returns false if there is no old belt in
    /// an open gun.
    /// </summary>
    public static bool DropsBelt(Controller controller, FirearmHandsInputTranslator translator)
    {
        if (!IsActive(controller))
        {
            return false;
        }

        // A double press of the reload key counts as a single one first, which closes the cover.
        if (Current is { _kind: StepKind.MagazineIn, _coverDone: true, _wentOn: true, _closedAgain: true } && !OpenCover(controller, again: true))
        {
            return false;
        }

        if (Current is not { _kind: StepKind.OpenCover } step)
        {
            return false;
        }

        if (step.Waiting)
        {
            step.Drop(translator);
        }
        else
        {
            step._next = translator;
            step._nextUnloads = false;
            step._nextDrops = true;
        }

        return true;
    }

    /// <summary>The game's own quick reload, which would not start while the gun is not in its normal position.</summary>
    private void Drop(FirearmHandsInputTranslator translator)
    {
        Magazines.Key = translator;
        Magazines.Quick = true;
        try
        {
            translator.QuickReload();
        }
        finally
        {
            Magazines.Key = null;
        }

        if (Current == this)
        {
            GoOn(); // there is no other belt
        }
    }

    /// <summary>Checking the gun and the like has to wait: the hands are busy with an open gun or a magazine.</summary>
    public bool HandsFull => Waiting || _coverDone || _kind is StepKind.OpenCover or StepKind.BreakAction;

    public static bool IsActiveFor(FirearmHandsInputTranslator translator) =>
        translator._player?.HandsController?.TryCast<Controller>() is { } controller && IsActive(controller);

    /// <summary>
    /// A break-action gun is put away before the new round is in. A gun that was loaded and not opened yet keeps a round.
    /// </summary>
    public static bool LeavesEmpty(Controller controller, bool wasLoaded)
    {
        if (!IsActive(controller) || Current!._kind != StepKind.BreakAction || (wasLoaded && !Current._inserting))
        {
            return false;
        }

        var state = Guns.StateOf(Current._animator);
        return state != ReloadEnd && (!BreakAction.Loads(state)
            || Current.TimeIn(state, FirearmsAnimator.HANDS_LAYER_INDEX) < BreakAction.InsertedAt(controller));
    }

    /// <summary>The rack key also closes a gun that is open. Returns true if the press was meant for that.</summary>
    public static bool RackCloses(Controller controller)
    {
        if (!IsActive(controller))
        {
            return false;
        }

        if (Current!.WaitsToClose)
        {
            Current.CloseCover();
            return true;
        }

        if (Current._kind != StepKind.BreakAction)
        {
            return false;
        }

        if (Current._inserting && !Current._wentOn && !Current.Waiting && Plugin.RememberPress.Value)
        {
            Current._closeNext = true;
        }

        return true;
    }

    /// <summary>The last step of loading a belt-fed or break-action gun.</summary>
    public void CloseCover()
    {
        Waiting = false;
        WaitsToClose = false;
        _elapsed = 0f;
        _hold.Release();
    }

    /// <summary>Closes the cover with the belt still in, with the end of the animation that puts one in.</summary>
    private void CloseAgain()
    {
        var controller = _controller;
        var start = Cover.For(controller)?.CloseAt ?? 0.75f;
        var opened = Waiting;
        GunEvents.Drop(_animator, _animator.GetCurrentAnimatorStateInfo(FirearmsAnimator.HANDS_LAYER_INDEX).fullPathHash);
        GunEvents.Drop(_animator, Guns.StateOf(_animator));
        GunEvents.Drop(_animator, ReloadIn); // or everything before the start would happen at once
        if (_armedBefore is { } armed && controller.Item.Armed != armed)
        {
            controller.SetArm(armed); // opening the cover can change it
        }

        Begin(StepKind.MagazineIn, controller, pretendLoaded: Guns.NeedsCocking(controller.Item));
        if (Current != null)
        {
            Current._wentOn = true;
            Current._coverDone = true;
            Current._closedAgain = true;
            var closed = !opened && _animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, ReloadEnd);
            Current.Play(closed ? ReloadEnd : ReloadIn, closed ? 0f : start);
        }
    }

    private void TickOpenCover(int state, bool free, int layer)
    {
        if (_controller.CurrentOperation?.TryCast<PullOutMag>() != null)
        {
            // The belt was dragged out in the inventory.
            Begin(StepKind.MagazineOut, _controller);
            if (Current != null)
            {
                Current._awaitsGame = true;
            }

            return;
        }

        if (!free || _controller.IsAiming || LeftHandBusy || !InputPatch.CanReload(_controller)
            || Cover.For(_controller) is not { } cover)
        {
            CloseAgain();
            return;
        }

        if (Waiting)
        {
            _hold.Hold();
            return;
        }

        if (state == _idle || _elapsed > LongestSeconds)
        {
            if (_elapsed > GiveUpSeconds)
            {
                Current = null;
            }

            return;
        }

        if (!cover.OpenAt.TryGetValue(state, out var openAt) || TimeIn(state, layer) < openAt)
        {
            return;
        }

        Waiting = true;
        _hold.Hold();
        if (_next != null)
        {
            var translator = _next;
            _next = null;
            if (_nextDrops)
            {
                Drop(translator);
            }
            else if (_nextUnloads)
            {
                Keys.Press(translator, ECommand.UnloadMagazine);
            }
            else
            {
                Keys.PressNext(translator);
            }
        }
    }

    /// <summary>The reload key was handled. Follows the reload of a break-action gun if the game started one.</summary>
    public static void BeginBreakAction(Controller controller)
    {
        if (controller.CurrentOperation?.TryCast<ReloadBarrel>() != null)
        {
            Begin(StepKind.BreakAction, controller);
        }
    }

    /// <summary>The new round is going into a break-action gun, or is already in. Not while it waits for one.</summary>
    public bool Inserting => _inserting && (!Waiting || WaitsToClose);

    /// <summary>Goes on to the next pause of a break-action gun.</summary>
    public void NextPart()
    {
        Waiting = false;
        WaitsToClose = false;
        _elapsed = 0f;
        _hold.Release();
    }

    /// <summary>
    /// Here the game is in the middle of its own reload all the time. It finishes that by itself if the gun is put away.
    /// </summary>
    private void TickBreakAction(int state, int layer)
    {
        var reloading = _controller.CurrentOperation?.TryCast<ReloadBarrel>() != null;

        // At the end of inserting the game may already see the gun as ready.
        var valid = reloading || (_inserting && _controller.CurrentOperation?.TryCast<Idling>() != null);
        if (Waiting)
        {
            if (valid && !LeftHandBusy)
            {
                _hold.Hold();
            }
            else
            {
                Plugin.LogSource.LogInfo($"The open gun closes: {_controller.CurrentOperation?.GetType().Name}, left hand busy {LeftHandBusy}.");
                GoOn();
            }

            return;
        }

        if ((state == _idle && !reloading && (_moved || _elapsed > GiveUpSeconds)) || _elapsed > LongestSeconds)
        {
            Current = null;
            return;
        }

        // With a slow frame it can already be at the start of closing.
        var here = _inserting ? state == ReloadEnd || (BreakAction.Loads(state) && TimeIn(state, layer) >= BreakAction.InsertedAt(_controller)) : BreakAction.Loads(state);
        if (_wentOn || !valid || !here)
        {
            return;
        }

        // First the barrel is open and empty, then the new round is in.
        _wentOn = _inserting;
        _inserting = true;
        if (LeftHandBusy)
        {
            return;
        }

        if (_next != null || _closeNext)
        {
            _next = null; // already pressed
            return;
        }

        Waiting = true;
        WaitsToClose = _wentOn;
        _hold.Hold();
    }

    /// <summary>How far the state that plays, or that is about to, has got. From 0 to 1.</summary>
    private float TimeIn(int state, int layer)
    {
        var now = _animator.GetCurrentAnimatorStateInfo(layer);
        return now.fullPathHash == state ? now.normalizedTime
            : _animator.IsInTransition(layer) && _animator.GetNextAnimatorStateInfo(layer) is var next && next.fullPathHash == state
                ? next.normalizedTime : 0f;
    }

    /// <summary>
    /// The new belt is in, stop before the cover closes. The game ends its reload only after that, so it is ended here.
    /// Returns true while waiting.
    /// </summary>
    private bool WaitToClose(int state, int layer)
    {
        if (_coverDone || _wentOn || _kind != StepKind.MagazineIn || state != ReloadIn
            || Cover.For(_controller) is not { } cover || TimeIn(state, layer) < cover.CloseAt)
        {
            return false;
        }

        _coverDone = true;
        if (LeftHandBusy || !InsertedForGame() || !InputPatch.CanReload(_controller))
        {
            return false;
        }

        Waiting = true;
        WaitsToClose = true;
        _aimed = _controller.IsAiming;
        _hold.Hold();
        if (_next != null || _rackNext)
        {
            _next = null;
            _rackNext = false;
            CloseCover();
        }

        return true;
    }

    /// <summary>Makes the game see the magazine as inserted. False if it still has something to do, such as loading a round.</summary>
    private bool InsertedForGame()
    {
        if (_controller.CurrentOperation?.TryCast<ReloadMag>() is { } reload)
        {
            if (reload.ReloadExternalMagResult?.PopNewAmmoResult != null)
            {
                return false;
            }

            reload.OnMagInsertedToWeapon();
            if (_controller.CurrentOperation?.TryCast<ReloadMag>() != null)
            {
                reload.OnIdleStartEvent();
            }
        }

        return _controller.CurrentOperation?.TryCast<Idling>() != null;
    }

    /// <summary>The gun stands still where the reload would end, until the player does the next step.</summary>
    public bool Waiting { get; private set; }

    /// <summary>
    /// The keys belong to this step alone. ManualBolties would otherwise block clicks and work the bolt of a gun that was
    /// not bolted since the last shot.
    /// </summary>
    public bool OwnsKeys => Waiting || _kind is StepKind.OpenCover or StepKind.MagazineOut or StepKind.BreakAction;

    /// <summary>The magazine is out and the hand is ready to put in the next one.</summary>
    public bool WaitsForMagazine => Waiting && _kind == StepKind.MagazineOut;

    /// <summary>
    /// The magazine was pulled out while the rig had no free space, holding it until the player presses reload
    /// to perform UI Fixes' in-place swap (or cancels).
    /// </summary>
    public bool IsPendingSwap => _pendingSwap;

    /// <summary>
    /// Step 1 of a two-step UI Fixes in-place magazine swap: plays the pull-out animation and pauses with the
    /// magazine out, without dropping it or inserting the next magazine yet.
    /// </summary>
    public static bool BeginPendingSwap(Controller controller)
    {
        var weapon = controller.Item;
        var old = weapon?.GetCurrentMagazine();
        var slot = weapon?.GetMagazineSlot();
        if (weapon == null || old == null || slot == null || weapon.MustBoltBeOpennedForExternalReload
            || controller.Blindfire || controller.CurrentOperation?.TryCast<Idling>() is not { } idling
            || !TyfonCompat.CanSwap(controller))
        {
            return false;
        }

        var fromOpenCover = Current is { CoverOpened: true } open && open._controller == controller ? open : null;

        idling.SetTriggerPressed(false);
        idling.State = Player.EOperationState.Finished;
        var operation = controller.InitiateOperation<PullOutMag>();
        operation.Start(old, slot, Callbacks.Nothing);

        Begin(StepKind.MagazineOut, controller);
        if (Current == null)
        {
            return true;
        }

        Current._awaitsGame = false;
        Current._pendingSwap = true;
        Current._pendingSwapSlot = slot;
        if (fromOpenCover != null)
        {
            Current._animator.ResetTrigger(MagazineOutTrigger);
            if (Current._beltSound != null)
            {
                controller._weaponSoundPlayer?.SoundEventHandler(Current._beltSound);
                Current._beltSound = null;
            }
        }

        return true;
    }

    /// <summary>Step 2 of a two-step UI Fixes in-place swap: runs the swap transaction and transitions into insert.</summary>
    public static bool CompletePendingSwap(Controller controller)
    {
        if (Current is not { _pendingSwap: true } step || step._controller != controller)
        {
            return false;
        }

        step._swapInProgress = true;
        step._swapCompleted = true;
        step._swapStartedAt = step._elapsed;
        if (TyfonCompat.TrySwap(controller, skipPullOut: true, onFailed: step.FailPendingSwap))
        {
            return true;
        }

        step._swapInProgress = false;
        step._swapCompleted = false;
        return false;
    }

    private void FailPendingSwap()
    {
        if (Current != this)
        {
            return;
        }

        _swapInProgress = false;
        _swapCompleted = false;
        TyfonCompat.ClearSkipPullOut();
        GoOn();
    }

    /// <summary>
    /// If a deferred in-place swap is cancelled without pressing reload, the magazine never left the weapon slot in
    /// inventory — restore its 3D mesh and animator flags so the gun remains visually and functionally intact.
    /// </summary>
    private void RestorePendingSwap()
    {
        if (!_pendingSwap || _swapCompleted || _pendingSwapRestored)
        {
            return;
        }

        _pendingSwapRestored = true;
        TyfonCompat.ClearSkipPullOut();
        try
        {
            if (_controller == null || _controller._player?.HandsController != _controller)
            {
                return;
            }

            var weapon = _controller.Item;
            var mag = weapon?.GetCurrentMagazine();
            var slot = _pendingSwapSlot ?? weapon?.GetMagazineSlot();
            if (weapon == null || mag == null || slot == null)
            {
                return;
            }

            if (_pendingSwapMagRemoved && Singleton<ObjectsFactory>.Instantiated)
            {
                var magObj = Singleton<ObjectsFactory>.Instance.CreateItem(mag, true);
                if (magObj != null)
                {
                    _controller.Firearms.SetupMod(slot, magObj);
                }
            }

            var hands = _controller.FirearmsAnimator;
            hands.SetMagInWeapon(true);
            hands.SetAmmoOnMag(mag.Count);
            hands.SetMagTypeCurrent(mag.magAnimationIndex);
            _controller.RecalculateErgonomic();
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not restore magazine visual after cancelled swap: {ex}");
        }
    }

    /// <summary>Goes on with the animation, which brings the gun back to its normal position.</summary>
    public void GoOn()
    {
        if (_kind == StepKind.OpenCover)
        {
            CloseAgain();
            return;
        }

        if (!Waiting)
        {
            return;
        }

        if (_pendingSwap && !_swapCompleted && _pendingSwapMagRemoved)
        {
            RestorePendingSwap();
        }

        Waiting = false;
        WaitsToClose = false;
        _wentOn = true;
        _elapsed = 0f;
        _hold.Release();
    }

    /// <summary>No more pauses in this reload.</summary>
    public void Stop()
    {
        GoOn();
        _wentOn = true;
    }

    /// <summary>The fire button during a reload. Returns true if the click was meant for that.</summary>
    public bool Click(FirearmHandsInputTranslator translator)
    {
        if (_kind == StepKind.Cock)
        {
            return true; // the game sees the gun as ready halfway, and a shot would cut the animation short
        }

        if (Waiting)
        {
            if (Plugin.ClickNext.Value)
            {
                Keys.PressNext(translator);
            }
            else if (_kind == StepKind.BreakAction && !WaitsToClose)
            {
                NextPart(); // puts the round in
            }
            else if (WaitsForMagazine && Plugin.ClickInserts.Value)
            {
                Keys.Press(translator, ECommand.ReloadWeapon);
            }
            else if (!WaitsToClose) // closing is up to the player
            {
                GoOn(); // ready to shoot again as soon as the gun is back up
            }

            return true;
        }

        if (_kind == StepKind.BreakAction)
        {
            if (Plugin.ClickNext.Value && !Plugin.ClickToStop.Value && !Plugin.IgnoreExtraClicks.Value)
            {
                Remember(translator);
            }

            return true;
        }

        if (_kind == StepKind.OpenCover || _coverDone)
        {
            return true; // for the game the gun is ready, but its cover is still open
        }

        if (!_wentOn && _kind == StepKind.MagazineOut && Plugin.KeepPose.Value && !Plugin.ClickNext.Value && Plugin.ClickToStop.Value)
        {
            _next = null;
            Stop(); // the magazine still comes out, then the gun goes straight back up
            LetGo();
            return true;
        }

        if (!_wentOn && _kind == StepKind.MagazineOut && Plugin.KeepPose.Value && !Plugin.ClickNext.Value && Plugin.ClickInserts.Value)
        {
            _next = Plugin.IgnoreExtraClicks.Value ? _next : translator;
            return true;
        }

        if (_wentOn || !Plugin.KeepPose.Value || !Plugin.ClickNext.Value || _kind is not (StepKind.MagazineOut or StepKind.MagazineIn))
        {
            return false;
        }

        if (Plugin.ClickToStop.Value)
        {
            Stop();
            LetGo();
        }
        else if (!Plugin.IgnoreExtraClicks.Value)
        {
            var closes = _kind == StepKind.MagazineIn && Cover.For(_controller) != null;
            _rackNext |= _kind == StepKind.MagazineIn && !closes;
            _next = _kind == StepKind.MagazineOut || closes ? translator : _next;
        }

        return true;
    }

    /// <summary>Cancelled while the magazine is still coming out: it falls to the ground instead of going into the gear.</summary>
    private void LetGo() => _drops = !_pendingSwap && _kind == StepKind.MagazineOut && _controller.CurrentOperation?.TryCast<PullOutMag>() != null;

    /// <summary>
    /// The magazine is out of the gun, so the hand lets go of it and the gun comes back up at once. A belt-fed gun has its
    /// cover open by then, so there the animation plays to its end. Returns true if the animation was left.
    /// </summary>
    private bool TickDrop(bool free, int layer)
    {
        if (free)
        {
            _drops = false;
            Magazines.DropLast(_controller);
            return false;
        }

        if (_controller.CurrentOperation?.TryCast<PullOutMag>() is not { _isMagPulledOut: true, _isMagPutToRig: false, _magazineWithBelt: false } operation)
        {
            return false;
        }

        GunEvents.Drop(_animator, _animator.GetCurrentAnimatorStateInfo(layer).fullPathHash);
        GunEvents.Drop(_animator, Guns.StateOf(_animator));
        operation.OnMagPuttedToRig(); // for the game it is in the gear for a moment, and is thrown out in the next frame
        _animator.CrossFadeInFixedTime(_idle, LeaveSeconds, layer, 0f);
        return true;
    }

    /// <summary>Releases a paused cover step before an in-place swap runs its own full animation.</summary>
    public static void ReleaseForSwap(Controller controller)
    {
        if (Current is { _kind: StepKind.OpenCover } step && step._controller == controller)
        {
            Current = null;
        }
    }

    /// <summary>The game started to put a magazine in. Goes on from where the gun waits.</summary>
    public static void InsertFromHere(Controller controller)
    {
        var step = Current;
        if (step is not { WaitsForMagazine: true } || step._controller != controller)
        {
            return;
        }

        Current = null;
        var animator = step._animator;
        animator.ResetTrigger(ReloadTrigger);
        animator.ResetTrigger(ReloadFastTrigger);
        GunEvents.Drop(animator, step._last);
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        var next = step._continueWith == ReloadIn && animator.HasState(layer, ReloadInDrum) && animator.GetFloat(NewMagazineType) > 0f
            ? ReloadInDrum : step._continueWith;
        animator.CrossFadeInFixedTime(next, BlendSeconds, layer, 0f);
    }

    /// <summary>The game's own reload, which is still going on while an open break-action gun waits.</summary>
    public static bool Owns(IntPtr operation) =>
        Current is { _kind: StepKind.BreakAction } step && step._controller != null && step._controller.CurrentOperation?.Pointer == operation;

    public static bool IsActive(Controller controller) => Current != null && Current._controller == controller;

    /// <summary>The magazine is being swapped on an open-bolt gun that is not cocked, and it has to stay that way.</summary>
    public static bool KeepsUncocked(Controller controller) => Current is { _skipRacking: true } step && step._controller == controller;

    /// <summary>A key press during a step starts the next one as soon as the gun is ready.</summary>
    public void Remember(FirearmHandsInputTranslator translator)
    {
        // Letting go of the unload keys, such as Alt+R, can count as pressing reload.
        var sameKeys = _kind is StepKind.OpenCover or StepKind.MagazineOut && !Plugin.OneKey.Value && !Keys.Sending && _elapsed < SameKeysSeconds;
        if (_kind == StepKind.OpenCover && !Keys.EveryStep)
        {
            return; // the belt has to come out first
        }

        if (_kind == StepKind.MagazineIn && !_coverDone && !BreakAction.ReloadCloses && Cover.For(_controller) != null)
        {
            return; // one press too many must not close the cover
        }

        if (_kind != StepKind.Cock && Plugin.RememberPress.Value && !sameKeys)
        {
            _next = translator;
            _nextUnloads = false;
        }
    }

    /// <summary>The unload key while the cover opens takes the belt out right after that.</summary>
    public void RememberUnload(FirearmHandsInputTranslator translator)
    {
        if (_kind == StepKind.OpenCover && Plugin.RememberPress.Value)
        {
            _next = translator;
            _nextUnloads = true;
            _nextDrops = false;
        }
    }

    /// <summary>The same for the rack key.</summary>
    public void RememberRack() => _rackNext = _kind is not (StepKind.Cock or StepKind.OpenCover) && Plugin.RememberPress.Value;

    /// <summary>True while the rack key works the gun.</summary>
    public static bool IsRacking(Controller controller) => IsActive(controller) && Current!._kind == StepKind.Cock;

    public static bool TryCock(Controller controller)
    {
        var weapon = controller.Item;
        if (IsActive(controller) && (Current!._kind == StepKind.OpenCover || Current.WaitsToClose))
        {
            return false; // not with an open cover
        }

        if (!Guns.CanRack(controller) || !Guns.NeedsCocking(weapon) || CockAnimation.For(controller) is not { } animation)
        {
            return false;
        }

        var hands = controller.FirearmsAnimator;
        var caught = weapon.HasChambers && hands.GetBoltCatch();
        var state = caught ? animation.Catch : animation.Charge;
        var start = caught ? animation.CatchStart : animation.ChargeStart;
        // Racking is quick and leaves the hand on the grip, so the player can keep aiming. The game itself lowers most guns
        // for it until the player has enough mastery.
        if (weapon.IsBeltMachineGun)
        {
            controller.CurrentOperation.TryCast<Idling>()!.DisableAimingOnReload();
        }

        // Without a chamber no round moves, and the animation itself tells the game that the gun is cocked.
        if (weapon.HasChambers && !Chamber(controller, weapon))
        {
            return false;
        }

        if (state == 0)
        {
            controller.CurrentOperation.FastForward();
            controller.SetArm(true);
            return true;
        }

        Begin(StepKind.Cock, controller);
        if (Current != null)
        {
            var playing = Guns.StateOf(Current._animator);
            if (playing != Current._idle)
            {
                GunEvents.Drop(Current._animator, playing);
            }

            Current._racking = state;
            Current._leaveAt = state == animation.Charge ? animation.LeaveAt : 0f;
        }

        Current?.Play(state, start);
        return true;
    }

    /// <summary>The game racks a loaded gun, which throws out the round. From here on it counts as racking like any other.</summary>
    public static void RackedByGame(Controller controller)
    {
        _keepsAim = null;
        if (Plugin.ManualCocking.Value && Guns.Racks(controller) && !IsActive(controller)
            && controller.CurrentOperation?.TryCast<Rechamber>() != null)
        {
            Begin(StepKind.Cock, controller);
            FreeBolt(controller);
            if (Current != null && CockAnimation.For(controller) is { Exists: true } animation)
            {
                Current.PlayInstead(animation, controller.CurrentOperation.TryCast<Rechamber>()!);
            }
        }
    }

    /// <summary>Racks a loaded gun with the same animation as an empty one.</summary>
    private void PlayInstead(CockAnimation animation, Rechamber operation)
    {
        // The animation of a reload does not throw out a round, so that has to be done here.
        var state = animation.Charge;
        var start = animation.ChargeStart;
        var ejects = GunEvents.Has(_animator, state, "ShellEject");
        if (!animation.ReplacesGame || (!ejects && operation._ammoFromMagToChamber == null))
        {
            // With the last round only the game's own animation leaves the bolt open.
            state = animation.GameRack;
            start = state == 0 ? 0f : animation.GameStart(_animator);
            ejects = true;
            // A few guns, like the Makarov, have one of their own for the last round.
            if (operation._ammoFromMagToChamber == null && _controller.Item.GetCurrentMagazine() != null
                && _animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, RackLastRound))
            {
                state = RackLastRound;
                start = 0f;
            }

            // The game itself only starts it from the normal position.
            if (state == 0 || (start <= 0f && Guns.StateOf(_animator) == _idle))
            {
                return;
            }
        }

        var playing = Guns.StateOf(_animator);
        if (playing != _idle)
        {
            GunEvents.Drop(_animator, playing);
        }

        _controller.FirearmsAnimator.Rechamber(false); // or the game's own would start as well
        _racking = state;
        if (!ejects)
        {
            _loaded = operation;
            _ejectAt = GunEvents.TimeOf(_animator, state, "AddAmmoInChamber") * EjectBefore;
        }

        Play(state, start);
    }

    private static readonly int RackLastRound = Animator.StringToHash("Hands.RECHAMBER CATCH");

    /// <summary>While the game thinks that the bolt is locked back, no animation can move it.</summary>
    private static void FreeBolt(Controller controller)
    {
        if (controller.Item.HasChambers && controller.Item.ChamberAmmoCount > 0 && controller.FirearmsAnimator.GetBoltCatch())
        {
            controller.FirearmsAnimator.SetBoltCatch(false);
        }
    }

    /// <summary>The next round is about to go in, so the old one must be out by now.</summary>
    public static void ThrowOutRound(Controller controller)
    {
        var operation = _loaded;
        if (operation == null)
        {
            return;
        }

        _loaded = null;
        if (controller.CurrentOperation?.TryCast<Rechamber>() is { } current && current.Pointer == operation.Pointer)
        {
            operation.RemoveAmmoFromChamber();
            operation.OnShellEjectEvent();
        }
    }

    private const float EjectBefore = 0.85f;

    private static Rechamber? _loaded;
    private static float _ejectAt;

    private void Play(int state, float start)
    {
        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        if (start > 0f)
        {
            var length = Mathf.Max(_animator.GetCurrentAnimatorStateInfo(layer).length, 0.01f);
            _animator.CrossFade(state, LongBlendSeconds / length, layer, start);
            return;
        }

        _animator.CrossFadeInFixedTime(state, BlendSeconds, layer, 0f);
    }

    /// <summary>The game is about to rack a loaded gun and would lower it for that.</summary>
    public static void KeepAim(Controller controller)
    {
        if (Plugin.ManualCocking.Value && Guns.Racks(controller) && !controller.Item.IsBeltMachineGun)
        {
            _keepsAim = controller;
            _keepsAimFrame = Time.frameCount;
        }
    }

    private static Controller? _keepsAim;
    private static int _keepsAimFrame;

    /// <summary>
    /// The game ignores the aim key while a round goes into the chamber. Returns true if it must not handle this.
    /// </summary>
    public static bool HandleAim(Controller controller, bool aim)
    {
        if (!ReferenceEquals(_keepsAim, null) && _keepsAimFrame == Time.frameCount && _keepsAim == controller)
        {
            return !aim;
        }

        if (!IsRacking(controller) || controller.CurrentOperation?.TryCast<Idling>() != null)
        {
            return false;
        }

        Current!._aimNext = aim;
        if (!aim)
        {
            controller.IsAiming = false;
        }

        return true;
    }

    /// <summary>With a round in the chamber the bolt always closes. Inserting a magazine would lock it back.</summary>
    public static bool KeepsBoltFree(Controller controller) =>
        IsRacking(controller) && controller.Item.HasChambers && controller.Item.ChamberAmmoCount > 0
        && controller.CurrentOperation?.TryCast<Rechamber>() == null;

    /// <summary>
    /// Moves the round, then uses the last part of the game's own action for inserting a magazine. It shows the round
    /// when the animation gets there, and finishes properly if the gun is put away halfway.
    /// </summary>
    private static bool Chamber(Controller controller, Weapon weapon)
    {
        var magazine = weapon.GetCurrentMagazine();
        var moved = magazine.Cartridges.PopTo(controller._player.InventoryController, weapon.Chambers[0].CreateItemAddress());
        if (weapon.ChamberAmmoCount == 0)
        {
            return false;
        }

        StartingCock = true;
        try
        {
            controller.CurrentOperation.State = Player.EOperationState.Finished;
            var operation = controller.InitiateOperation<InsertMag>();
            operation.Start(new InsertMagResult(weapon, magazine, true, null, moved.Value), Callbacks.Nothing);
            operation._magAppeared = true;
            operation._magInserted = true;
            controller.FirearmsAnimator.ResetInsertMagInInventoryMode();
            if (weapon.ReloadMode == Weapon.EReloadMode.InternalMagazine)
            {
                controller.FirearmsAnimator.SetIsExternalMag(false);
            }
        }
        finally
        {
            StartingCock = false;
        }

        return true;
    }

    /// <summary>An open-bolt gun that is not cocked would fire anyway. Returns true if it only clicks.</summary>
    public static bool BlocksTrigger(Controller controller)
    {
        var weapon = controller.Item;
        if (weapon.HasChambers || !Plugin.ManualCocking.Value || !Guns.Handles(controller))
        {
            return false;
        }

        if (IsActive(controller) && Current!._kind == StepKind.Cock)
        {
            return true;
        }

        if (!Guns.NeedsCocking(weapon) || CockAnimation.For(controller) is not { Exists: true })
        {
            return false;
        }

        if (!Guns.IsIdle(controller))
        {
            return true;
        }

        var animator = Guns.UnityAnimator(controller)!;
        if (animator.HasState(FirearmsAnimator.HANDS_LAYER_INDEX, EmptyClick))
        {
            animator.CrossFadeInFixedTime(EmptyClick, 0f, FirearmsAnimator.HANDS_LAYER_INDEX, 0f);
        }

        return true;
    }

    public static void TickCurrent()
    {
        var step = Current;
        if (step == null)
        {
            return;
        }

        try
        {
            step.Tick();
        }
        catch (Exception ex)
        {
            Current = null;
            Plugin.LogSource.LogError($"Reload step {step._kind} failed: {ex}");
        }
    }

    private void Tick()
    {
        _elapsed += Time.deltaTime;
        if (_kind == StepKind.Draw && _pretendLoaded && _controller != null && _animator != null
            && !_controller.Item.HasChambers && Guns.StateOf(_animator) == Drawing)
        {
            _pretendLoaded = false;
            _controller.FirearmsAnimator.SetHammerArmed(_controller.Item.Armed);
        }

        var held = _controller != null && _animator != null && _controller._player?.HandsController == _controller;
        _held |= held;
        if (!held)
        {
            // Put away or dropped. While drawing it may not be in the player's hands yet.
            if (_held || _elapsed > GiveUpSeconds)
            {
                Current = null;
            }

            return;
        }

        var layer = FirearmsAnimator.HANDS_LAYER_INDEX;
        var state = Guns.StateOf(_animator!);
        var free = _controller!.CurrentOperation?.TryCast<Idling>() != null;
        if (_pendingSwap && free && !_pendingSwapMagRemoved)
        {
            _pendingSwapMagRemoved = true;
            if (_wentOn && !_swapCompleted)
            {
                RestorePendingSwap();
            }
        }

        if (_swapInProgress)
        {
            if (_elapsed - _swapStartedAt > 1f)
            {
                FailPendingSwap();
            }
            else
            {
                _hold.Hold();
                return;
            }
        }

        _moved |= state != _idle;
        if (_kind == StepKind.BreakAction)
        {
            TickBreakAction(state, layer);
            return;
        }

        if (_drops && TickDrop(free, layer))
        {
            return;
        }

        if (_awaitsGame)
        {
            if (free && _elapsed < GiveUpSeconds)
            {
                _hold.Hold(); // the game starts to take the belt out in a moment
                return;
            }

            _awaitsGame = false;
            _hold.Release();
            _animator!.ResetTrigger(MagazineOutTrigger); // this one starts the reload, which is already playing
            if (free)
            {
                CloseAgain(); // it did not
                return;
            }

            if (_beltSound != null)
            {
                _controller._weaponSoundPlayer?.SoundEventHandler(_beltSound);
                _beltSound = null;
            }
        }

        if (_skipRacking && state != _seen)
        {
            _seen = state;
            var other = CockAnimation.WithoutRacking(_animator!, state, _idle);
            if (other != 0)
            {
                GunEvents.Drop(_animator!, state);
                _animator!.CrossFadeInFixedTime(other, BlendSeconds, layer, 0f);
                return;
            }
        }

        if (_kind == StepKind.OpenCover)
        {
            TickOpenCover(state, free, layer);
            return;
        }

        if (free && _aimNext is { } aim)
        {
            _aimNext = null;
            if (_controller.IsAiming != aim)
            {
                _controller.SetAim(aim);
            }
        }

        if (_kind == StepKind.Cock && free)
        {
            FreeBolt(_controller); // the round is in
        }

        if (_loaded != null && _kind == StepKind.Cock && _animator!.GetCurrentAnimatorStateInfo(layer) is var now
            && now.fullPathHash == _racking && now.normalizedTime >= _ejectAt)
        {
            ThrowOutRound(_controller);
        }

        if (_leaveAt > 0f && LeaveRacking(state, layer))
        {
            return;
        }

        if (Wait(state, free, layer))
        {
            return;
        }

        if (state == _idle)
        {
            if (_moved && free)
            {
                End();
            }
            else if (!_moved && !free && !_pushed && _elapsed > StartSeconds && _kind is StepKind.MagazineOut or StepKind.MagazineIn)
            {
                // A few guns, like the M60, can only start this from the open inventory.
                _pushed = true;
                var start = _kind == StepKind.MagazineIn && _animator!.HasState(layer, ReloadStartEmpty) ? ReloadStartEmpty : ReloadStart;
                if (_animator!.HasState(layer, start))
                {
                    _animator.CrossFadeInFixedTime(start, BlendSeconds, layer, 0f);
                }
            }
            else if (!_moved && _elapsed > GiveUpSeconds)
            {
                End();
            }

            return;
        }

        if (free && _elapsed > (_kind == StepKind.Cock ? LongestRackSeconds : LongestSeconds))
        {
            End(); // something else is playing by now
            return;
        }

        Pretend();
        if (_kind == StepKind.MagazineIn && (free || _skipRacking) && !_animator!.IsInTransition(layer))
        {
            LeaveMagazineIn(layer);
        }
    }

    /// <summary>The bolt was pulled, now the animation would go on to the magazine. Brings the gun back up instead.</summary>
    private bool LeaveRacking(int state, int layer)
    {
        if (state == _racking)
        {
            if (_animator.IsInTransition(layer) || _animator.GetCurrentAnimatorStateInfo(layer).normalizedTime < _leaveAt)
            {
                return false;
            }
        }
        else if (state == _idle)
        {
            return false; // did not start yet
        }

        _leaveAt = 0f;
        GunEvents.Drop(_animator, _racking);
        GunEvents.Drop(_animator, state);
        _animator.CrossFadeInFixedTime(_idle, LeaveSeconds, layer, 0f);
        return true;
    }

    /// <summary>
    /// Stops where the gun would go back to its normal position. By then the game sees it as ready, so anything else the
    /// player does, such as changing weapons, ends the wait and the animation goes on.
    /// </summary>
    private bool Wait(int state, bool free, int layer)
    {
        var last = _last;
        _last = state;
        if (Waiting)
        {
            if (!free || InventoryEndsIt || (_controller.IsAiming && !_aimed) || LeftHandBusy
                || !InputPatch.CanReload(_controller))
            {
                GoOn();
                return false;
            }

            _aimed &= _controller.IsAiming;
            _hold.Hold();
            return true;
        }

        // With an empty belt the M60E4 always goes on to putting in a new one, even if there is none.
        if (_wentOn && _kind == StepKind.MagazineOut && state == ReloadIn && _controller.Item.GetCurrentMagazine() == null
            && _animator.HasState(layer, CoverCloses))
        {
            GunEvents.Drop(_animator, state);
            _animator.CrossFadeInFixedTime(CoverCloses, BlendSeconds, layer, 0f);
            return true;
        }

        if (WaitToClose(state, layer))
        {
            return true;
        }

        if (_wentOn || state == last || state == _idle)
        {
            return false;
        }

        var next = _kind switch
        {
            StepKind.MagazineOut when TakesOut.Contains(last) && !TakesOut.Contains(state) => last == ReloadOutMag ? ReloadInMag : ReloadIn,
            _ => 0,
        };
        if (next != 0 && !free)
        {
            _last = last; // the game is not done with the magazine yet, so look again in the next frame
            return false;
        }

        return next != 0 && StartWaiting(next, layer);
    }

    /// <summary>Opening a door and the like moves the left hand, which needs the animator to run.</summary>
    private bool LeftHandBusy => _controller.IsInInteraction();

    /// <summary>A gun with an open cover stays open. All others have a pose of their own for the inventory.</summary>
    private bool InventoryEndsIt => _controller.InventoryOpened && Cover.For(_controller) == null;

    private bool StartWaiting(int next, int layer)
    {
        if (InventoryEndsIt || !_animator.HasState(layer, next) || !InputPatch.CanReload(_controller)
            || (!Plugin.KeepPose.Value && _last != CoverCloses))
        {
            return false;
        }

        Waiting = true;
        _continueWith = next;
        _aimed = _controller.IsAiming;
        _hold.Hold();
        if (_next != null)
        {
            var translator = _next;
            _next = null;
            Keys.Press(translator, ECommand.ReloadWeapon);
        }

        return true;
    }

    /// <summary>
    /// With the bolt locked back most guns only know how to go on by releasing it. Then the animation stops at its end,
    /// so continue with the one for a gun that is ready.
    /// </summary>
    private void LeaveMagazineIn(int layer)
    {
        var info = _animator.GetCurrentAnimatorStateInfo(layer);
        var caught = info.fullPathHash == ReloadIn && _controller.FirearmsAnimator.GetBoltCatch();
        var ended = !info.loop && info.normalizedTime >= (caught ? 0.95f : 1f);
        _endedFrames = ended ? _endedFrames + 1 : 0;
        if (_endedFrames < 3)
        {
            return;
        }

        _endedFrames = 0;
        var next = info.fullPathHash != ReloadEnd && _animator.HasState(layer, ReloadEnd) ? ReloadEnd : _idle;
        _animator.CrossFadeInFixedTime(next, BlendSeconds, layer, 0f);
    }

    private void Pretend()
    {
        if (!_pretendLoaded)
        {
            return;
        }

        if (_controller.Item.HasChambers)
        {
            _controller.FirearmsAnimator.SetAmmoInChamber(1f);
        }
        else
        {
            _controller.FirearmsAnimator.SetHammerArmed(true);
        }
    }

    private void End()
    {
        Current = null;
        var weapon = _controller.Item;
        var hands = _controller.FirearmsAnimator;
        if (_kind == StepKind.Cock)
        {
            if (!weapon.Armed)
            {
                _controller.SetArm(true);
            }

            FreeBolt(_controller);
        }

        // The game blocks the trigger until the normal position reports its start. When that animation does not begin
        // exactly at 0, this only happens after it has played once, which takes seconds.
        if (_kind != StepKind.Draw && Guns.StateOf(_animator) == _idle)
        {
            _controller.CurrentOperation?.TryCast<Idling>()?.OnIdleStartEvent();
        }

        if (_pretendLoaded)
        {
            if (weapon.HasChambers)
            {
                hands.SetAmmoInChamber(weapon.ChamberAmmoCount);
            }
            else
            {
                hands.SetHammerArmed(weapon.Armed);
            }
        }

        if (_rackNext && Plugin.ManualCocking.Value)
        {
            if (TryCock(_controller))
            {
                return;
            }

            if (_kind == StepKind.MagazineIn)
            {
                Keys.RackLoaded(_controller);
                return;
            }
        }

        // After the magazine is in, the only step left is cocking. One press too many must not take it out again.
        if (_next != null && (_kind == StepKind.MagazineOut || Guns.NeedsCocking(weapon)))
        {
            Keys.Press(_next, ECommand.ReloadWeapon);
        }
    }
}
