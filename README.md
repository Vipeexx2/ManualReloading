# ManualReloading

A client mod for **SPT 5.0.1** and **SPT 4.1.7** that splits the reload into steps you do yourself, inspired by *Beyond Citadel*. Idea/suggestion by DocTahFrek

![Taking the magazine out, putting the next one in and racking the gun by hand](media/showcase.gif)

## What it does

1. **Magazine out.** Press Tarkov's *Detach magazine* key. The gun stays in the reload position.
2. **Magazine in.** Press *Reload weapon*. The reload goes on from there and the gun comes back up.
3. **Rack it.** If the chamber is empty, press *Unload chamber*, or your own Rack Key if you set one. Your character never does this on their own.

- **No free first round.** A gun with an empty chamber stays that way when you draw it or start a raid.
- **Know your gun.** Nothing tells you that the chamber is empty. Check it, or hear the click. Racking a loaded gun throws out the round.
- **Rack while aiming.** You stay on the sights, except with belt-fed machine guns.
- **Looted guns are not chambered.** Rack every gun you find in a raid before you use it, shotguns and snipers too. Guns that scavs, PMCs and bosses were using are already racked, unless they have no ammo.
- **Belt-fed guns can have four steps.** Turn on Belt-Fed Cover Steps in F12 for this. Unload opens the cover, unload or reload takes the belt out, reload puts the next one in, reload, *Unload chamber* or the Rack Key closes the cover. Then rack it if needed. A quick reload opens the cover and drops the belt. With it off, the cover opens and closes along with the belt.
- **Guns that also take single rounds, like the AXMC, Model 700 and SKS with a detachable magazine.** Without a loaded spare magazine, *Reload weapon* tops up the one in the gun round by round. This opens and closes the bolt, so the gun is racked afterwards.
- **Break-action guns with one barrel, like the MP-18, have three steps.** Reload or unload opens it and throws out the old shell, reload or left click puts a new one in, *Unload chamber* or the Rack Key closes it. If you put the gun away before the new shell is in, you keep the shell and the gun is empty.
- **Revolvers.** *Detach magazine* opens the cylinder, each left click puts in one round, and reload closes it whenever you want. In single action you also cock the hammer yourself after each shot, with reload, *Unload chamber* or the Rack Key. Works with the RSh-12 and the Chiappa Rhinos.
- **Grenade launchers.** The M32 loads like a revolver, the FN40GL and the M203 like the MP-18. The GP-25 and GP-34 have nothing to open, so they keep their normal reload.
- **Modded guns.** Guns are recognised by their animations, so most guns added by other mods should work. Fully custom animations may not.

Aim or press unload again to bring the gun back up without finishing the reload.

Pump shotguns, the Mosin and other guns loaded round by round keep their normal reload, only the first round is up to you. For the rest of those, get [ManualShotguns](https://github.com/Vipeexx2/ManualShotguns) and [ManualBolties](https://github.com/Vipeexx2/ManualBolties). All three work together or on their own. Use ManualBolties 2.0.0 and ManualShotguns 2.0.0 or newer. Older ManualBolties versions still have the revolvers, which are part of this mod now.

## Controls

| Key | Action |
|---|---|
| Detach magazine | Take the magazine out. Without space for it, it drops to the ground. With Tyfon's UI Fixes *Reload Magazines In-Place* on, it is swapped with the next magazine in the rig instead |
| Reload weapon | Put the next magazine in. With [Magazine Check Interrupt](https://sp-mod.com/mod/2643/magazine-check-interrupt), also while you hold the magazine to check it |
| Unload chamber | Rack the gun. Throws out a round that is already in the chamber. Closes a belt-fed or break-action gun that is open |
| Rack Key (set it in F12) | The same |
| Fire | While the magazine comes out: cancel and drop it to the ground. While the gun waits in the reload position: bring it back up. Can also do the next step, see F12 |
| Quick reload | Drop the magazine to the ground |

All but the Rack Key are Tarkov's own, found in Settings > Controls. You can also set separate keys for unloading, inserting and racking in F12, or turn on Reload Key Does Every Step to use just one key.

With ManualBolties or ManualShotguns installed, these three keys work there too: the Unload Key starts and stops loading, the Insert Key puts in one round, and the Rack Key works the bolt or pump and closes the gun.

**Tyfon's UI Fixes.** When *Reload Magazines In-Place* is enabled (F12, section *I. Item Swapping*) and there is no room in the rig for the old magazine, taking it out pauses in the reload position without dropping it, and pressing reload swaps it in-place with the next compatible magazine in the rig (and if *Always Reload Magazines In-Place* is on, it swaps in-place even when there is space). Cancelling while waiting brings the gun back up with the old magazine still in it, and manual racking still applies if enabled. With the setting off, or on Quick reload, the normal behaviour is unchanged.

## Install

1. Download the zip for your SPT version from [Releases](https://github.com/Vipeexx2/ManualReloading/releases/latest). The two are not interchangeable.
2. Close the game and the server, then extract the zip into your SPT folder, the one with `EscapeFromTarkov.exe` in it. You should end up with `BepInEx/plugins/ManualReloading/ManualReloading.dll`.

## Settings (F12)

| Setting | Default |
|---|---|
| Enabled (turns the whole mod on or off) | On |
| Unload Key | Not set (uses *Detach magazine*) |
| Insert Key | Not set (uses *Reload weapon*) |
| Rack Key | Not set (uses *Unload chamber*) |
| Keep Tarkov Keys | Off |
| Reload Key Does Every Step | Off |
| Hold Reload Key To Load | Off |
| Remember Early Press | On |
| Left Click Does Next Step | Off |
| Left Click Inserts Magazine | Off |
| Ignore Extra Clicks | On |
| Click Again To Stop | On |
| Manual Magazines | On |
| Pause Between Steps | On |
| Manual Revolvers | On |
| Manual Underbarrel Launchers | On |
| Belt-Fed Cover Steps | Off |
| Manual Racking | On |
| No Racking When Drawing | On |
| Looted Guns Not Chambered | On |
| Racking Animation | Jam clearing |
| Manual Revolver Cocking | On |
| Manual Cocking After Empty Click | On |

It is not recommended to change Pause Between Steps, Belt-Fed Cover Steps or Racking Animation. With the pauses off, the cover steps on, or with the Shortened or Normal animation, things do not always work as expected.

## Build

Needs the .NET 10 SDK and an SPT install that has been started at least once. `Spt` is 5 for SPT 5.0 and 4 for SPT 4.1.7.

```
dotnet build -c Release -p:Spt=5 -p:SptDir="C:\SPT"
dotnet build -c Release -p:Spt=4 -p:SptDir="C:\SPT 4.1.7"
```

See also: [ManualBolties](https://github.com/Vipeexx2/ManualBolties) and [ManualShotguns](https://github.com/Vipeexx2/ManualShotguns)

## License

[MIT](LICENSE)
