using Comfort.Common;

namespace ManualReloading;

internal static class Callbacks
{
    /// <summary>Some actions of the game need something to call when they are done.</summary>
#if SPT5
    public static readonly Callback Nothing = (Action<IResult>)(_ => { });
#else
    public static readonly Callback Nothing = _ => { };
#endif

    public static Callback OnFailure(Action onFailed) =>
#if SPT5
        (Action<IResult>)(result =>
        {
            if (result.Failed)
            {
                onFailed();
            }
        });
#else
        result =>
        {
            if (result.Failed)
            {
                onFailed();
            }
        };
#endif
}
