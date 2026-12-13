using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace Talkto.App.Views.Notes;

/// <summary>
/// The few animations the Notes page uses. All run on the compositor (opacity, translation, scale: no layout), end in about 200 ms
/// with an ease-out, and do nothing at all when Windows' "Animation effects" is off.
/// </summary>
internal static class Motion
{
    private static readonly UISettings Ui = new();
    public static bool Enabled => Ui.AnimationsEnabled;

    private static CubicBezierEasingFunction EaseOut(Compositor c) => c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));

    /// <summary>Fades in while rising from <paramref name="dy"/> px below (cards on first load, the undo bar).</summary>
    public static void RiseIn(UIElement el, int delayMs = 0, float dy = 12, int ms = 220)
    {
        if (!Enabled) return;
        var v = ElementCompositionPreview.GetElementVisual(el);
        var c = v.Compositor; var ease = EaseOut(c);
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);

        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f); fade.InsertKeyFrame(1f, 1f, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms); fade.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        v.StartAnimation("Opacity", fade);

        var rise = c.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0f, new Vector3(0, dy, 0)); rise.InsertKeyFrame(1f, Vector3.Zero, ease);
        rise.Duration = TimeSpan.FromMilliseconds(ms); rise.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        v.StartAnimation("Translation", rise);
    }

    /// <summary>Grows from slightly smaller while fading in (the editor sheet, a card that was just added).</summary>
    public static void Pop(UIElement el, int ms = 200)
    {
        if (!Enabled) return;
        var v = ElementCompositionPreview.GetElementVisual(el);
        var c = v.Compositor; var ease = EaseOut(c);
        v.CenterPoint = new Vector3(el.ActualSize.X / 2, el.ActualSize.Y / 2, 0);

        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f); fade.InsertKeyFrame(1f, 1f, ease); fade.Duration = TimeSpan.FromMilliseconds(ms);
        v.StartAnimation("Opacity", fade);

        var grow = c.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0f, new Vector3(0.96f, 0.96f, 1f)); grow.InsertKeyFrame(1f, Vector3.One, ease); grow.Duration = TimeSpan.FromMilliseconds(ms);
        v.StartAnimation("Scale", grow);
    }

    /// <summary>A card rises 2 px under the pointer and settles back.</summary>
    public static void Lift(UIElement el, bool up)
    {
        if (!Enabled) return;
        var v = ElementCompositionPreview.GetElementVisual(el);
        var c = v.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        var a = c.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(1f, new Vector3(0, up ? -2 : 0, 0), EaseOut(c)); a.Duration = TimeSpan.FromMilliseconds(120);
        v.StartAnimation("Translation", a);
    }

    /// <summary>From now on, a card that is moved by the layout (another card added or removed, the window resized) glides there.</summary>
    public static void GlideWhenMoved(UIElement el)
    {
        if (!Enabled) return;
        var v = ElementCompositionPreview.GetElementVisual(el);
        var c = v.Compositor;
        var move = c.CreateVector3KeyFrameAnimation();
        move.Target = "Offset";
        move.InsertExpressionKeyFrame(1f, "this.FinalValue", EaseOut(c)); move.Duration = TimeSpan.FromMilliseconds(260);
        var set = c.CreateImplicitAnimationCollection();
        set["Offset"] = move;
        v.ImplicitAnimations = set;
    }
}
