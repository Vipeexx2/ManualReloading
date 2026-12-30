using AnimationEventSystem;
using EFT;
using UnityEngine;

namespace ManualReloading;

/// <summary>Reads the events the game attached to a weapon animation, so guns added by mods work without knowing their ids.</summary>
internal static class GunEvents
{
    public static bool Has(Animator animator, int state, string name)
    {
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                if (events![i].FunctionName == name)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The bolt can be heard moving, so the animation really works it.</summary>
    public static bool MovesBolt(Animator animator, int state)
    {
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                if (events![i].FunctionName == "Sound" && events[i].Parameter?.StringParam?.StartsWith("Bolt") == true)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>When the bolt, slide or pump is first heard, from 0 to 1. 0 if never.</summary>
    public static float BoltStarts(Animator animator, int state)
    {
        var first = 0f;
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                var sound = events![i].FunctionName == "Sound" ? events[i].Parameter?.StringParam : null;
                if (sound != null && (sound.StartsWith("Bolt") || sound.StartsWith("Slide") || sound.StartsWith("Pump"))
                    && (first == 0f || events[i].Time < first))
                {
                    first = events[i].Time;
                }
            }
        }

        return first;
    }

    /// <summary>When the first sound with one of these in its name is heard, from 0 to 1. 0 if never.</summary>
    public static float SoundTime(Animator animator, int state, params string[] names)
    {
        var first = 0f;
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                var sound = events![i].FunctionName == "Sound" ? events[i].Parameter?.StringParam : null;
                if (sound != null && names.Any(name => sound.Contains(name)) && (first == 0f || events[i].Time < first))
                {
                    first = events[i].Time;
                }
            }
        }

        return first;
    }

    /// <summary>When the event comes, from 0 at the start of the animation to 1 at its end. 0 if there is none.</summary>
    public static float TimeOf(Animator animator, int state, string name)
    {
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                if (events![i].FunctionName == name)
                {
                    return events[i].Time;
                }
            }
        }

        return 0f;
    }

    /// <summary>All times of an event, in order.</summary>
    public static List<float> TimesOf(Animator animator, int state, string name)
    {
        var times = new List<float>();
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var events = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.AnimationEvents;
            for (var i = 0; i < (events?.Count ?? 0); i++)
            {
                if (events![i].FunctionName == name)
                {
                    times.Add(events[i].Time);
                }
            }
        }

        times.Sort();
        return times;
    }

    /// <summary>
    /// When an animation is left early the game sends all of its remaining events at once, so a skipped one would still
    /// cock the gun and play the sounds. Makes it look finished, so that there are none left.
    /// </summary>
    public static void Drop(Animator animator, int state)
    {
        var behaviours = animator.GetBehaviours(state, FirearmsAnimator.HANDS_LAYER_INDEX);
        for (var b = 0; b < (behaviours?.Length ?? 0); b++)
        {
            var container = behaviours![b]?.TryCast<AnimationEventsStateBehaviour>()?.EventsContainer;
            if (container != null)
            {
                container._previousNormalizedTime = 0.99999f;
            }
        }
    }
}
