using System.Text.Json.Serialization;

namespace ValoCapture.Core.Settings;

/// <summary>ウィンドウの位置と大きさ（WPF の論理単位）。</summary>
public sealed record WindowBounds(double Left, double Top, double Width, double Height)
{
    [JsonIgnore] public double Right => Left + Width;
    [JsonIgnore] public double Bottom => Top + Height;

    [JsonIgnore]
    public bool IsValid => double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
                           && Width > 0 && Height > 0;
}

/// <summary>ビューアのウィンドウを画面（作業領域）に収める計算。</summary>
public static class WindowLayout
{
    /// <summary>既定の大きさがこれより作業領域に近いときは、窮屈なので最大化して開く。</summary>
    public const double FitMargin = 40;

    /// <summary>
    /// 保存した位置がなければ、既定の大きさを作業領域の中央に置く。
    /// 作業領域に余裕をもって収まらないとき（フル HD で表示スケールが大きいときなど）は最大化を勧める。
    /// </summary>
    public static (WindowBounds Bounds, bool Maximize) Initial(WindowBounds workArea, double preferredWidth, double preferredHeight)
    {
        var fits = preferredWidth + FitMargin <= workArea.Width && preferredHeight + FitMargin <= workArea.Height;
        var width = Math.Min(preferredWidth, Math.Max(workArea.Width - FitMargin, 0));
        var height = Math.Min(preferredHeight, Math.Max(workArea.Height - FitMargin, 0));
        var bounds = new WindowBounds(
            workArea.Left + (workArea.Width - width) / 2,
            workArea.Top + (workArea.Height - height) / 2,
            width, height);
        return (bounds, !fits);
    }

    /// <summary>
    /// 保存した位置を、いちばん重なる作業領域に収めて返す。どの作業領域ともタイトルバーが重ならない
    /// （モニターを外した・解像度を下げたなど）ときは null。
    /// </summary>
    public static WindowBounds? Restore(WindowBounds saved, IReadOnlyList<WindowBounds> workAreas, double minWidth, double minHeight)
    {
        if (!saved.IsValid) return null;

        // タイトルバー（上端の帯）が見えている作業領域を選ぶ。ドラッグで動かせるようにするため
        var titleBar = new WindowBounds(saved.Left, saved.Top, saved.Width, Math.Min(saved.Height, 32));
        WindowBounds? best = null;
        double bestArea = 0;
        foreach (var area in workAreas)
        {
            if (!area.IsValid) continue;
            var overlap = IntersectionArea(titleBar, area);
            if (overlap > bestArea) { best = area; bestArea = overlap; }
        }
        if (best is null) return null;

        var width = Math.Min(Math.Max(saved.Width, minWidth), best.Width);
        var height = Math.Min(Math.Max(saved.Height, minHeight), best.Height);
        var left = Math.Clamp(saved.Left, best.Left, best.Right - width);
        var top = Math.Clamp(saved.Top, best.Top, best.Bottom - height);
        return new WindowBounds(left, top, width, height);
    }

    private static double IntersectionArea(WindowBounds a, WindowBounds b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w > 0 && h > 0 ? w * h : 0;
    }
}
