using BepInEx.Configuration;
using EFT;
using EFT.InputSystem;
using UnityEngine;
using Controller = EFT.Player.FirearmController;
#if SPT5
using BepInEx.Unity.IL2CPP.Configuration;
#endif

namespace ManualReloading;

/// <summary>The keys the player can choose in the settings.</summary>
internal static class Keys
{
    /// <summary>The command comes from one of these keys and not from the game's own.</summary>
    public static bool Sending { get; private set; }

    /// <summary>The press does whatever step comes next, whichever key each step normally has.</summary>
    public static bool EveryStep => Plugin.OneKey.Value || _next;

    private static bool _next;

    private static readonly List<KeyCode[]> Binds = new();

    /// <summary>The game's reload key does nothing because of the player's own insert key.</summary>
    public static bool InsertReplacesReload =>
        Replaces(Plugin.InsertKey, EGameKey.ReloadWeapon, Plugin.OneKey.Value || Plugin.KeepGameKeys.Value);

    /// <summary>The same for the key that takes the magazine out.</summary>
    public static bool UnloadReplacesGame => Replaces(Plugin.UnloadKey, EGameKey.UnloadMagazine, Plugin.KeepGameKeys.Value);

    /// <summary>Two different keys can both work. If they are the same, a press would do two steps at once.</summary>
    private static bool Replaces(ConfigEntry<KeyboardShortcut> own, EGameKey name, bool both)
    {
        if (!IsSet(own) || !both)
        {
            return IsSet(own);
        }

        GameKeys.Read(name, KeyCode.R, Binds);
        return Binds.Any(keys => Array.IndexOf(keys, own.Value.MainKey) >= 0);
    }

    public static bool IsSet(ConfigEntry<KeyboardShortcut> key) => key.Value.MainKey != KeyCode.None;

    public static void Tick()
    {
        var unload = Presses(Plugin.UnloadKey);
        var insert = Presses(Plugin.InsertKey);
        var rack = Presses(Plugin.CockKey);
        var most = Math.Max(unload, Math.Max(insert, rack));
        if (most < 0 && _rackUntil <= 0f)
        {
            return; // nearly every frame ends here
        }

        if (Cursor.visible)
        {
            _rackUntil = 0f;
            return;
        }

        if (most < 0)
        {
            if (_rackUntil > 0f)
            {
                RackAgain();
            }

            return;
        }

        _rackUntil = 0f;

        // With R and Alt+R both in use, Alt+R must not count as R.
        if (rack == most && !Rack() && Plugin.RememberPress.Value)
        {
            _rackUntil = Time.time + RememberSeconds;
        }

        if (unload == most)
        {
            Send(ECommand.UnloadMagazine);
        }

        if (insert == most && !OtherMods.Insert())
        {
            Send(ECommand.ReloadWeapon);
        }
    }

    /// <summary>
    /// The number of extra keys, such as Alt, if it was pressed just now, or -1. The shortcut's own IsDown() fails while
    /// any other key is held, such as the ones for walking.
    /// </summary>
    private static int Presses(ConfigEntry<KeyboardShortcut> key)
    {
        var shortcut = key.Value;
        if (shortcut.MainKey == KeyCode.None || !Input.GetKeyDown(shortcut.MainKey))
        {
            return -1;
        }

        var count = 0;
        foreach (var modifier in shortcut.Modifiers)
        {
            if (!Input.GetKey(modifier))
            {
                return -1;
            }

            count++;
        }

        return count;
    }

    public static bool Held(ConfigEntry<KeyboardShortcut> key)
    {
        if (!Input.GetKey(key.Value.MainKey))
        {
            return false;
        }

        foreach (var modifier in key.Value.Modifiers)
        {
            if (!Input.GetKey(modifier))
            {
                return false;
            }
        }

        return true;
    }

    private const float RememberSeconds = 0.6f;

    /// <summary>Until when to keep trying a press of the rack key that came while the gun was busy. 0: none.</summary>
    private static float _rackUntil;

    private static void RackAgain()
    {
        if (Rack())
        {
            _rackUntil = 0f;
        }
        else if (Time.time > _rackUntil)
        {
            _rackUntil = 0f;
            var controller = GamePlayerOwner.MyPlayer?.HandsController?.TryCast<Controller>();
            if (controller != null)
            {
                var animator = Guns.UnityAnimator(controller);
                Plugin.LogSource.LogInfo($"Rack key ignored, the gun is busy: {controller.CurrentOperation?.GetType().Name}, animation {(animator == null ? 0 : Guns.StateOf(animator))}, aiming {controller.IsAiming}, chamber {controller.Item.ChamberAmmoCount}, can reload {InputPatch.CanReload(controller)}.");
            }
        }
    }

    /// <summary>Returns false if the gun is only too busy right now.</summary>
    private static bool Rack()
    {
        if (OtherMods.Rack())
        {
            return true;
        }

        var controller = GamePlayerOwner.MyPlayer?.HandsController?.TryCast<Controller>();
        if (controller != null && (Hammer.Cock(controller) || Step.RackCloses(controller) || Cylinder.RackCloses(controller)
            || Underbarrel.RackCloses(controller)))
        {
            return true;
        }

        if (controller == null || !Plugin.ManualCocking.Value || !Guns.Racks(controller) || controller.IsInLauncherMode())
        {
            return true;
        }

        if (Step.IsActive(controller))
        {
            if (!Step.Current!.Waiting)
            {
                Step.Current.RememberRack();
            }
        }
        else if (InputPatch.CanReload(controller))
        {
            return Step.TryCock(controller) || RackLoaded(controller) || !CanEverRack(controller);
        }
        else if (controller.Item.BoltAction || Guns.LoadsByRound(controller))
        {
            Send(ECommand.ChamberUnload); // after a shot ManualBolties and ManualShotguns rack with this
        }
        else
        {
            return !CanEverRack(controller);
        }

        return true;
    }

    /// <summary>There is a round to load or to throw out.</summary>
    private static bool CanEverRack(Controller controller) =>
        Guns.NeedsCocking(controller.Item) || (controller.Item.HasChambers && controller.Item.ChamberAmmoCount > 0);

    /// <summary>
    /// Racking a gun that is already loaded throws out the round, like the game's own key for it. If it did nothing,
    /// pressing the key would tell the player whether there was a round in the chamber.
    /// </summary>
    public static bool RackLoaded(Controller controller)
    {
        if (!controller.Item.HasChambers || controller.Item.ChamberAmmoCount == 0 || !Guns.CanRack(controller))
        {
            return false;
        }

        Send(ECommand.ChamberUnload);
        return true;
    }

    /// <summary>Goes the same way as the game's own keys, so other mods see it too.</summary>
    private static void Send(ECommand command)
    {
        if (Translator is { } translator)
        {
            Press(translator, command);
        }
    }

    public static FirearmHandsInputTranslator? Translator =>
#if SPT5
        GamePlayerOwner.MyHandsInputTranslator?.TryCast<FirearmHandsInputTranslator>();
#else
        GamePlayerOwner.MyPlayer?.GetComponent<GamePlayerOwner>()?.HandsInputTranslator?.TryCast<FirearmHandsInputTranslator>();
#endif

    public static void PressNext(FirearmHandsInputTranslator translator)
    {
        _next = true;
        try
        {
            Press(translator, ECommand.ReloadWeapon);
        }
        finally
        {
            _next = false;
        }
    }

    public static void Press(FirearmHandsInputTranslator translator, ECommand command)
    {
        Sending = true;
        try
        {
            translator.TranslateCommand(command);
        }
        finally
        {
            Sending = false;
        }
    }
}
