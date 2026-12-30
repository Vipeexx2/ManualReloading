using Comfort.Common;
using EFT.InputSystem;
using EFT.Settings;
using UnityEngine;

namespace ManualReloading;

/// <summary>What the player has set in the game's own control settings.</summary>
internal static class GameKeys
{
    public static bool Held(List<KeyCode[]> binds)
    {
        foreach (var keys in binds)
        {
            var held = true;
            foreach (var key in keys)
            {
                held &= Input.GetKey(key);
            }

            if (held)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns true if the game reacts when the key is let go.</summary>
    public static bool Read(EGameKey name, KeyCode fallback, List<KeyCode[]> binds)
    {
        binds.Clear();
        var firesOnRelease = true;
        try
        {
            var groups = Singleton<SettingsManager>.Instance?.Control?.Settings?.GetAllKeyBindings();
            for (var i = 0; i < (groups?.Length ?? 0); i++)
            {
                var group = groups![i];
                if (group == null || group.keyName != name)
                {
                    continue;
                }

                firesOnRelease = group.pressType == EPressType.Release;
                for (var v = 0; v < (group.variants?.Count ?? 0); v++)
                {
                    var source = group.variants![v];
                    var keys = new List<KeyCode>();
                    for (var k = 0; k < (source?.keyCode?.Count ?? 0); k++)
                    {
                        keys.Add(source!.keyCode![k]);
                    }

                    if (keys.Count > 0 && !source!.isAxis)
                    {
                        binds.Add(keys.ToArray());
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Could not read the key for {name}: {ex}");
        }

        if (binds.Count == 0)
        {
            Plugin.LogSource.LogWarning($"No key found for {name}, so holding it uses {fallback}.");
            binds.Add(new[] { fallback });
        }

        return firesOnRelease;
    }
}
