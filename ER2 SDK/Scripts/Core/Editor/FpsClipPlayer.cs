using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

/// <summary>
/// Plays clips on the FPS hands of an animation tester, in the editor: one after the other, sampled about 60 times a
/// second. The Play buttons of the testers use it.
/// </summary>
public static class FpsClipPlayer
{
    /// <summary>A clip from one time to another: backwards when to comes before from</summary>
    public struct Step { public AnimationClip clip; public float from, to; }

    static readonly List<Step> steps = new List<Step>();
    static GameObject root;//the object with the Animation: the clips animate its children
    static int index;
    static double stepStart, lastSample;

    /// <summary>The clip from start to end, times in a row (none without a clip)</summary>
    public static List<Step> Forward(AnimationClip clip, int times = 1)
    {
        var list = new List<Step>();
        for (int i = 0; clip && i < times; i++)
            list.Add(new Step { clip = clip, from = 0, to = clip.length });
        return list;
    }

    /// <summary>The clip from end to start (none without a clip)</summary>
    public static List<Step> Backward(AnimationClip clip)
    {
        var list = new List<Step>();
        if (clip)
            list.Add(new Step { clip = clip, from = clip.length, to = 0 });
        return list;
    }

    public static void Play(GameObject animationRoot, List<Step> list)
    {
        Stop();
        if (!animationRoot || list.Count == 0)
            return;
        steps.AddRange(list);
        root = animationRoot;
        index = 0;
        stepStart = EditorApplication.timeSinceStartup;
        EditorApplication.update += Tick;
    }

    public static void Stop()
    {
        EditorApplication.update -= Tick;
        steps.Clear();
        root = null;
    }

    static void Tick()
    {
        double now = EditorApplication.timeSinceStartup;
        if (!root || index >= steps.Count)
        {
            Stop();
            return;
        }
        if (now - lastSample < 1 / 60.0)
            return;
        lastSample = now;
        Step step = steps[index];
        float length = Mathf.Abs(step.to - step.from), elapsed = (float)(now - stepStart);
        if (!step.clip || elapsed >= length)
        {
            if (step.clip)
                step.clip.SampleAnimation(root, step.to);
            index++;
            stepStart = now;
        }
        else
            step.clip.SampleAnimation(root, step.from + Mathf.Sign(step.to - step.from) * elapsed);
        InternalEditorUtility.RepaintAllViews();
        if (index >= steps.Count)
            Stop();
    }
}
