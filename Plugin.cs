using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
#if SPT5
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
#endif

namespace ManualReloading;

[BepInPlugin("com.vipeexx2.manualreloading", "ManualReloading", "1.0.2")]
[BepInDependency(TyfonCompat.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
#if SPT5
[BepInDependency("com.sptushonka.core", ">=5.0.1")]
public sealed class Plugin : BasePlugin
#else
[BepInDependency("com.SPT.core", "4.1.0")]
public sealed class Plugin : BaseUnityPlugin
#endif
{
    internal static ManualLogSource LogSource { get; private set; } = null!;
    internal static ConfigEntry<bool> Enabled { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualMagazines { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualCylinder { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualUnderbarrel { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualHammer { get; private set; } = null!;
    internal static ConfigEntry<bool> HammerAfterEmpty { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualCover { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualCocking { get; private set; } = null!;
    internal static ConfigEntry<bool> ManualDraw { get; private set; } = null!;
    internal static ConfigEntry<bool> EmptyLooted { get; private set; } = null!;
    internal static ConfigEntry<RackStyle> Racking { get; private set; } = null!;
    internal static ConfigEntry<bool> KeepPose { get; private set; } = null!;
    internal static ConfigEntry<bool> ClickNext { get; private set; } = null!;
    internal static ConfigEntry<bool> ClickInserts { get; private set; } = null!;
    internal static ConfigEntry<bool> HoldToLoad { get; private set; } = null!;
    internal static ConfigEntry<bool> IgnoreExtraClicks { get; private set; } = null!;
    internal static ConfigEntry<bool> ClickToStop { get; private set; } = null!;
    internal static ConfigEntry<bool> OneKey { get; private set; } = null!;
    internal static ConfigEntry<bool> RememberPress { get; private set; } = null!;
    internal static ConfigEntry<bool> KeepGameKeys { get; private set; } = null!;
    internal static ConfigEntry<KeyboardShortcut> UnloadKey { get; private set; } = null!;
    internal static ConfigEntry<KeyboardShortcut> InsertKey { get; private set; } = null!;
    internal static ConfigEntry<KeyboardShortcut> CockKey { get; private set; } = null!;

#if SPT5
    public override void Load()
    {
        LogSource = Log;
        SetUp(() => AddComponent<StepRunner>());
    }
#else
    private void Awake()
    {
        LogSource = Logger;
        SetUp(() => gameObject.AddComponent<StepRunner>());
    }
#endif

    private void SetUp(Action addRunner)
    {
        var menu = new SettingsMenu(Config);
        // Without a heading it is at the very top.
        Enabled = menu.Add("", "General", "Enabled", true,
            "Turns the whole mod on or off. Off: every gun reloads like in the normal game. Can be changed at any time.");

        UnloadKey = menu.Add("1. Controls", "Controls", "Unload Key", KeyboardShortcut.Empty,
            "Your own key for taking the magazine out. Not set: use Tarkov's Detach magazine key, which you can find and change in Settings > Controls. Once you set a key here, Detach magazine does nothing for guns with a magazine, unless Keep Tarkov Keys is on. With ManualBolties and ManualShotguns it also starts and stops loading, where Detach magazine keeps working too.");
        InsertKey = menu.Add("1. Controls", "Controls", "Insert Key", KeyboardShortcut.Empty,
            "Your own key for putting a magazine in. Not set: use Tarkov's Reload weapon key, which you can find and change in Settings > Controls. Once you set a key here, Reload weapon does nothing for guns with a magazine, unless Keep Tarkov Keys or Reload Key Does Every Step is on. With ManualBolties and ManualShotguns it also puts in one round or shell, where Reload weapon keeps working too.");
        CockKey = menu.Add("1. Controls", "Controls", "Rack Key", KeyboardShortcut.Empty,
            "Your own key for racking the gun. A round that is already in the chamber is thrown out. It also closes the MP-18 and belt-fed guns. Not set: use Tarkov's Unload chamber key, which you can find and change in Settings > Controls. Unload chamber still works if you set a key here. With ManualBolties and ManualShotguns it also works the bolt or pump after a shot, and closes the gun after loading.");
        KeepGameKeys = menu.Add("1. Controls", "Controls", "Keep Tarkov Keys", false,
            "For when you set your own Unload Key or Insert Key. On: Tarkov's Detach magazine and Reload weapon keys keep working next to yours. Off: your keys replace them. Unload chamber always keeps working.");
        OneKey = menu.Add("1. Controls", "Controls", "Reload Key Does Every Step", false,
            "On: every press of the reload key does the next step: magazine out, magazine in, rack. The Insert Key does the same if you set one, and the separate keys still work. Off: every step has its own key.");
        HoldToLoad = menu.Add("1. Controls", "Controls", "Hold Reload Key To Load", false,
            "Hold the reload key or the Insert Key to do step after step, let go to stop and bring the gun back up. A short press still works as usual.");
        RememberPress = menu.Add("1. Controls", "Controls", "Remember Early Press", true,
            "Pressing the key for the next step a little early does it as soon as the gun is ready. Off: such a press is ignored.");

        ClickNext = menu.Add("1. Controls", "Controls", "Left Click Does Next Step", false,
            "While the gun waits in the reload position, the fire button does the next step. Off: it brings the gun back up. Needs Pause Between Steps.");
        ClickInserts = menu.Add("1. Controls", "Controls", "Left Click Inserts Magazine", false,
            "While the magazine is out, the fire button puts the next one in and does nothing else. Off: it brings the gun back up. Left Click Does Next Step already includes this. Needs Pause Between Steps.");
        IgnoreExtraClicks = menu.Add("1. Controls", "Controls", "Ignore Extra Clicks", true,
            "A click only counts once the previous step is done, so clicking fast does not do more than you want. Off: one more click is remembered during a step.");
        ClickToStop = menu.Add("1. Controls", "Controls", "Click Again To Stop", true,
            "Clicking during a step finishes that step and brings the gun back up. Such a click then never counts as the next step, whatever Ignore Extra Clicks is set to.");

        ManualMagazines = menu.Add("2. Reload Steps", "General", "Manual Magazines", true,
            "The magazine has to come out before a new one goes in. Take it out with Tarkov's Detach magazine key, then put the next one in with the Reload weapon key. Off: the reload key does both in one go, like in the normal game.");
        KeepPose = menu.Add("2. Reload Steps", "General", "Pause Between Steps", true,
            "WARNING: turning this off is not recommended. Without the pauses, reloads do not always work as expected.\n\nThe gun stays in the reload position after each step and goes on from there with the next one. Aim or press unload again to bring it back up. Off: it goes back to its normal position after every step, and break-action guns like the MP-18 and the FN40GL do their whole reload at once.");
        ManualCylinder = menu.Add("2. Reload Steps", "General", "Manual Revolvers", true,
            "For revolvers and grenade launchers with a cylinder, like the RSh-12 and the M32. Tarkov's Detach magazine key or your Unload Key opens the cylinder, left click or your Insert Key puts in one round, reload, the Rack Key or Tarkov's Unload chamber key closes it. Off: they reload normally.");
        ManualUnderbarrel = menu.Add("2. Reload Steps", "General", "Manual Underbarrel Launchers", true,
            "For launchers under the barrel that open, like the M203. Reload opens it, reload or left click puts the grenade in, the Rack Key or Tarkov's Unload chamber key closes it. Launchers loaded from the front, like the GP-25, have nothing to open and always reload normally. Off: all of them reload normally.");
        ManualCover = menu.Add("2. Reload Steps", "General", "Belt-Fed Cover Steps", false,
            "WARNING: turning this on is not recommended. It does not always work as expected.\n\nOn belt-fed guns, opening and closing the cover are steps of their own: unload opens it, unload or reload takes the belt out, reload puts a new one in, reload, the Rack Key or Unload chamber closes it. Needs Manual Magazines and Pause Between Steps. Off: the cover opens and closes along with the belt.");

        ManualCocking = menu.Add("3. Racking", "General", "Manual Racking", true,
            "Your character never loads the first round by himself. After loading an empty gun, rack it with the Rack Key or Tarkov's Unload chamber key. Off: it is racked by itself.");
        ManualDraw = menu.Add("3. Racking", "General", "No Racking When Drawing", true,
            "A gun with a full magazine but an empty chamber stays that way when you draw it or start a raid with it. Off: it is racked by itself. Needs Manual Racking. Also for pump shotguns, the Mosin and other guns that are loaded round by round.");
        EmptyLooted = menu.Add("3. Racking", "General", "Looted Guns Not Chambered", true,
            "Guns you pick up in a raid have an empty chamber, so you have to rack them first. The round goes back into the magazine, or into your gear if the magazine is full. Guns that scavs, PMCs and bosses were using are racked, unless they have no ammo. Guns you brought into the raid stay as they are. Off: looted guns stay as you find them.");
        Racking = menu.Add("3. Racking", "General", "Racking Animation", RackStyle.JamClearing,
            "WARNING: changing this is not recommended. Shortened and Normal do not always work as expected.\n\nFor many guns the game racks with the animation of clearing a jam, in which you turn the gun to look into the chamber. Jam clearing: that animation, unchanged. Jam clearing, shortened: without most of the look at the start. Normal: the racking of the gun's normal reload. Guns with their own racking animation are not affected.");

        ManualHammer = menu.Add("3. Racking", "General", "Manual Revolver Cocking", true,
            "In single action, a revolver stays uncocked after a shot until you press the reload key, the Rack Key or Tarkov's Unload chamber key. In double action the trigger cocks it, so there is nothing to press.");
        HammerAfterEmpty = menu.Add("3. Racking", "General", "Manual Cocking After Empty Click", true,
            "Pulling the trigger on an empty revolver also leaves it uncocked. Off: it is cocked by itself after an empty click. Needs Manual Revolver Cocking.");

        try
        {
            Startup.CheckGame();
            Startup.EnableAll(
                new StepInputPatch(),
                new InputPatch(),
                new ReloadPatch(),
                new QuickReloadPatch(),
                new SkipPullOutForSwapPatch(),
                new MagazineInPatch(),
                new MagazineDraggedInPatch(),
                new DrawPatch(),
                new CockedPatch(),
                new BoltStaysBackPatch(),
                new RechamberPatch(),
                new RoundInPatch(),
                new PutAwayOpenPatch(),
                new CylinderStartPatch(),
                new CylinderRoundPatch(),
                new CylinderClosingPatch(),
                new UnderbarrelStartPatch(),
                new HammerShotPatch(),
                new HammerHidePatch(),
                new HammerDrawPatch(),
                new HammerReloadPatch(),
                new HammerPartsPatch(),
#if SPT5
                new OperationDurationPatch(),
#endif
                new BeltSoundPatch(),
                new AimPatch(),
                new RaidStartPatch(),
                new PickedUpPatch(),
                new DeathPatch(),
                new AnimationSpeedPatch());
            addRunner();
            TyfonCompat.Init();
            LogSource.LogInfo("ManualReloading loaded.");
        }
        catch (Exception ex)
        {
            LogSource.LogError($"ManualReloading is off because it does not work with this SPT version, look for an update of the mod. Details: {ex}");
        }
    }
}

/// <summary>Follows the step that is playing. Does nothing the rest of the time.</summary>
public sealed class StepRunner : MonoBehaviour
{
#if SPT5
    public StepRunner(IntPtr ptr) : base(ptr) { }
#endif

    private bool _on = true;

    private void Update()
    {
        if (!Plugin.Enabled.Value)
        {
            if (_on)
            {
                _on = false;
                Cylinder.Leave();
                Underbarrel.Leave();
                Hammer.Leave();
                Step.Current?.Stop(); // a gun that is waiting finishes its reload
            }

            Unfinished.Tick();
            Step.TickCurrent();
            return;
        }

        _on = true;
        Looted.EmptyWaiting();
        Unfinished.Tick();
        Keys.Tick();
        Hold.Tick();
        Step.TickCurrent();
        Cylinder.TickCurrent();
        Underbarrel.TickCurrent();
        Hammer.TickCurrent();
    }
}
