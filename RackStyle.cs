using System.ComponentModel;

namespace ManualReloading;

/// <summary>How to rack the guns for which the game uses the animation of clearing a jam.</summary>
public enum RackStyle
{
    [Description("Jam clearing")]
    JamClearing,

    [Description("Jam clearing, shortened")]
    JamClearingShortened,

    [Description("Normal")]
    Normal,
}
