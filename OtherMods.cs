using System.Reflection;

namespace ManualReloading;

/// <summary>
/// ManualBolties and ManualShotguns load their guns themselves. If one of them is installed, the keys chosen here work
/// for it as well. Neither is needed, and versions that do not know about this are left alone.
/// </summary>
internal static class OtherMods
{
    private static Func<bool>[]? _insert;
    private static Func<bool>[]? _rack;

    /// <summary>Returns true if one of them is loading a gun and took the key.</summary>
    public static bool Insert() => Ask(_insert ??= Find("Insert"));

    /// <summary>Returns true if one of them ended loading, or worked the bolt or pump.</summary>
    public static bool Rack() => Ask(_rack ??= Find("Rack"));

    private static bool Ask(Func<bool>[] mods)
    {
        foreach (var mod in mods)
        {
            try
            {
                if (mod())
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogError($"{mod.Method.DeclaringType?.Namespace} could not use the key: {ex}");
            }
        }

        return false;
    }

    /// <summary>Only looked up at the first press, when all mods are loaded.</summary>
    private static Func<bool>[] Find(string name)
    {
        var found = new List<Func<bool>>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var mod = assembly.GetName().Name;
            if (mod is not ("ManualBoltReload" or "ManualShotgun"))
            {
                continue;
            }

            var method = assembly.GetType($"{mod}.SharedKeys")?.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
            if (method != null && method.ReturnType == typeof(bool) && method.GetParameters().Length == 0)
            {
                found.Add((Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), method));
            }

            Plugin.LogSource.LogInfo($"{mod} found, {(method == null ? "but it is too old for" : "it also uses")} the {name} key.");
        }

        return found.ToArray();
    }
}
