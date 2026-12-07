using System.Text.Json;
using ValoCapture.Core.Settings;

namespace ValoCapture.Core.Tests;

public class WindowLayoutTests
{
    // フル HD のタスクバーを除いた作業領域（論理単位）
    private static readonly WindowBounds Scale100 = new(0, 0, 1920, 1032);
    private static readonly WindowBounds Scale125 = new(0, 0, 1536, 826);
    private static readonly WindowBounds Scale150 = new(0, 0, 1280, 688);

    [Fact]
    public void Initial_FitsCentered_WhenRoomy()
    {
        var (bounds, maximize) = WindowLayout.Initial(Scale100, 1520, 800);
        Assert.False(maximize);
        Assert.Equal(new WindowBounds(200, 116, 1520, 800), bounds);
    }

    [Theory]
    [MemberData(nameof(SmallAreas))]
    public void Initial_Maximizes_AndShrinksRestoreBounds_WhenTight(WindowBounds area)
    {
        var (bounds, maximize) = WindowLayout.Initial(area, 1520, 800);
        Assert.True(maximize);
        Assert.True(bounds.Left >= area.Left && bounds.Right <= area.Right);
        Assert.True(bounds.Top >= area.Top && bounds.Bottom <= area.Bottom);
    }

    public static TheoryData<WindowBounds> SmallAreas => new() { Scale125, Scale150 };

    [Fact]
    public void Restore_KeepsBounds_InsideWorkArea()
    {
        var saved = new WindowBounds(100, 50, 1200, 700);
        Assert.Equal(saved, WindowLayout.Restore(saved, [Scale100], 1000, 600));
    }

    [Fact]
    public void Restore_ShrinksAndMoves_WhenScaleGotLarger()
    {
        // 100% のときに保存した大きさを 150% で開く
        var restored = WindowLayout.Restore(new WindowBounds(300, 150, 1520, 800), [Scale150], 1000, 600);
        Assert.Equal(new WindowBounds(0, 0, 1280, 688), restored);
    }

    [Fact]
    public void Restore_PicksMonitorWithTitleBar()
    {
        var right = new WindowBounds(1920, 0, 1920, 1032);
        var restored = WindowLayout.Restore(new WindowBounds(2000, 100, 1200, 700), [Scale100, right], 1000, 600);
        Assert.Equal(new WindowBounds(2000, 100, 1200, 700), restored);
    }

    [Fact]
    public void Restore_ReturnsNull_WhenMonitorRemoved()
    {
        Assert.Null(WindowLayout.Restore(new WindowBounds(2000, 100, 1200, 700), [Scale100], 1000, 600));
    }

    [Fact]
    public void Restore_ReturnsNull_ForInvalidBounds()
    {
        Assert.Null(WindowLayout.Restore(new WindowBounds(0, 0, 0, 700), [Scale100], 1000, 600));
        Assert.Null(WindowLayout.Restore(new WindowBounds(double.NaN, 0, 1200, 700), [Scale100], 1000, 600));
    }

    [Fact]
    public void Settings_RoundTripWindowBounds()
    {
        var json = JsonSerializer.Serialize(new AppSettings { WindowBounds = new(10, 20, 1200, 700), WindowMaximized = true });
        Assert.DoesNotContain("\"Right\"", json);
        Assert.DoesNotContain("\"IsValid\"", json);
        var back = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Equal(new WindowBounds(10, 20, 1200, 700), back.WindowBounds);
        Assert.True(back.WindowMaximized);
    }
}
