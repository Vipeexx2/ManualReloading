using EFT;
using EFT.InputSystem;
using UnityEngine;
using Controller = EFT.Player.FirearmController;

namespace ManualReloading;

/// <summary>
/// Holding the reload key does step after step until it is let go. The game only reports the reload
/// key once it is released (its default), so this watches the keys itself. A short press still works as usual.
/// </summary>
internal static class Hold
{
    private const float HoldSeconds = 0.25f;
    private const float LateSeconds = 0.3f;

    private static readonly List<KeyCode[]> ReloadKeys = new();
    private static readonly Button Reload = new();

    private static bool _keysRead;
    private static bool _firesOnRelease;
    private static bool _gameKeyWorks;
    private static float _swallowUntil;

    private sealed class Button
    {
        public bool Down;
        public bool Loading;
        public bool Started;
        public bool Done;
        public float Since;

        public void Clear() => Down = Loading = Started = Done = false;
    }

    /// <summary>The game reports the key being let go as a reload, which must not do another step.</summary>
    public static bool Swallows()
    {
        var swallow = Time.time < _swallowUntil;
        _swallowUntil = 0f;
        return swallow;
    }

    public static void Tick()
    {
        var reload = Plugin.HoldToLoad.Value;
        if (!reload && !Reload.Down)
        {
            return;
        }

        // The binds can only be changed in a menu.
        if (Cursor.visible)
        {
            _keysRead = false;
            Reload.Clear();
            return;
        }

        if (!_keysRead)
        {
            _keysRead = true;
            _firesOnRelease = GameKeys.Read(EGameKey.ReloadWeapon, KeyCode.R, ReloadKeys);
            _gameKeyWorks = !Keys.InsertReplacesReload;
        }

        var held = (Keys.IsSet(Plugin.InsertKey) && Keys.Held(Plugin.InsertKey)) || (_gameKeyWorks && GameKeys.Held(ReloadKeys) && !WithModifier());
        if (Follow(Reload, reload && held))
        {
            _swallowUntil = _firesOnRelease && _gameKeyWorks ? Time.time + LateSeconds : 0f;
            Step.Current?.Stop();
            Cylinder.LetGo();
        }
    }

    /// <summary>Returns true when a key that did something is let go.</summary>
    private static bool Follow(Button button, bool held)
    {
        if (!held)
        {
            var used = button.Loading;
            button.Clear();
            return used;
        }

        var controller = GamePlayerOwner.MyPlayer?.HandsController?.TryCast<Controller>();
        if (!button.Down)
        {
            button.Down = true;
            button.Since = Time.time;
        }

        if (button.Done || Time.time - button.Since < HoldSeconds)
        {
            return false;
        }

        if (controller == null || (!Guns.Handles(controller) && !BreakAction.Is(controller) && !Cylinder.Is(controller)) || controller.IsInLauncherMode() || Keys.Translator is not { } translator)
        {
            button.Done = true;
            return false;
        }

        if (!button.Loading)
        {
            button.Loading = true;
            button.Started |= Step.IsActive(controller) || controller.Item.GetCurrentMagazine() == null;
        }

        Continue(button, controller, translator);
        return false;
    }

    /// <summary>Does the next step as soon as the gun is ready for it, and stops after the last one.</summary>
    private static void Continue(Button button, Controller controller, FirearmHandsInputTranslator translator)
    {
        if (Cylinder.Is(controller))
        {
            if (Cylinder.IsOpen(controller))
            {
                Cylinder.KeepLoading();
                button.Started = true;
            }
            else if (!button.Started && Guns.IsIdle(controller) && InputPatch.CanReload(controller))
            {
                button.Started = true;
                Keys.PressNext(translator);
            }

            return;
        }

        if (Step.IsActive(controller))
        {
            if (Step.Current!.Waiting)
            {
                Keys.PressNext(translator);
            }

            return;
        }

        if (!Guns.IsIdle(controller) || !InputPatch.CanReload(controller))
        {
            return;
        }

        var full = controller.Item.GetCurrentMagazine() != null || (BreakAction.Is(controller) && controller.Item.ChamberAmmoCount > 0);
        if (full && button.Started && !(Plugin.ManualCocking.Value && Guns.NeedsCocking(controller.Item)))
        {
            button.Done = true;
            return;
        }

        button.Started = true;
        Keys.PressNext(translator);
        button.Done = !Step.IsActive(controller) && Guns.IsIdle(controller); // nothing to put in
    }

    /// <summary>With these the reload key does something else.</summary>
    private static bool WithModifier() =>
        !Reload.Loading && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
            || Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));
}
