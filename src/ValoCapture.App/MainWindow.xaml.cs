using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ValoCapture.App.ViewModels;
using ValoCapture.Core.Settings;

namespace ValoCapture.App;

public partial class MainWindow : Window
{
    private const string PlayGlyphText = "";
    private const string PauseGlyphText = "";
    private const string FullscreenGlyphText = "";
    private const string ExitFullscreenGlyphText = "";

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool _isPlaying;
    private bool _playedSinceOpen;
    private TimeSpan _duration;

    // シークバーのドラッグ中。シークは溜まると最後の位置の表示が遅れるので、間隔を空けて最新の位置だけ出す
    private readonly DispatcherTimer _scrubTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _isScrubbing;
    private bool _resumeAfterScrub;
    private TimeSpan? _pendingScrub;

    // 動画を置き換えて開き直したときに戻す再生位置と再生中かどうか
    private (TimeSpan Position, bool Playing)? _restoreAfterOpen;

    // 全画面にする前の状態
    private bool _isFullscreen;
    private WindowState _restoreState;
    private WindowStyle _restoreStyle;
    private ResizeMode _restoreResize;

    // 最小化する前の状態（最小化から戻すときと、位置を保存するときに使う）
    private WindowState _stateBeforeMinimize = WindowState.Normal;

    // 左右のペインの幅とすき間
    private const double LeftPaneWidth = 236;
    private const double RightPaneWidth = 272;
    private const double PaneGap = 16;

    // 右のペインを出すと中央がこれより狭くなるときは、右のペインを自動で折りたたむ。
    // 操作行（再生・速度・音量・時刻補正）が 1 行に収まる幅の目安。フル HD で表示スケール 150% だと折りたたむ
    private const double MinCenterWidthWithRightPane = 880;

    // ウィンドウが狭くて右のペインを自動で折りたたむ状態か。狭いあいだに利用者が開いたときは _showRightWhileNarrow
    private bool _isNarrow;
    private bool _showRightWhileNarrow;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;

        _vm.SeekRequested += t => { Seek(t); Play(); };
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _positionTimer.Tick += (_, _) => UpdatePosition();
        _positionTimer.Start();
        _scrubTimer.Tick += (_, _) => FlushScrub();

        ApplyPaneLayout();
        OpenSelectedVideo();
    }

    /// <summary>
    /// 表示する前に、保存した位置と大きさを画面に収めて復元する。保存がない・使えないときは既定の大きさを作業領域の中央に置き、
    /// 作業領域に余裕がなければ（フル HD で表示スケールが大きいときなど）最大化する。
    /// </summary>
    public void RestorePlacement(WindowBounds? saved, bool maximized)
    {
        var restored = saved is null ? null : WindowLayout.Restore(saved, GetWorkAreas(), MinWidth, MinHeight);
        WindowBounds bounds;
        if (restored is not null) bounds = restored;
        else
        {
            var area = SystemParameters.WorkArea;
            (bounds, maximized) = WindowLayout.Initial(new WindowBounds(area.Left, area.Top, area.Width, area.Height), Width, Height);
        }
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        // 位置を決めてから最大化すると、その位置のモニターで最大化される
        WindowState = _stateBeforeMinimize = maximized ? WindowState.Maximized : WindowState.Normal;
    }

    /// <summary>保存する位置と大きさ（最大化・全画面のときは元に戻したときの位置）。一度も表示していなければ null。</summary>
    public (WindowBounds Bounds, bool Maximized)? GetPlacement()
    {
        var rect = RestoreBounds;
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return null;
        var state = _isFullscreen ? _restoreState : WindowState == WindowState.Minimized ? _stateBeforeMinimize : WindowState;
        var maximized = state == WindowState.Maximized;
        return (new WindowBounds(rect.Left, rect.Top, rect.Width, rect.Height), maximized);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized && !_isFullscreen) _stateBeforeMinimize = WindowState;
    }

    /// <summary>最小化していれば、最小化する前の状態（最大化など）に戻す。</summary>
    public void RestoreFromMinimized()
    {
        if (WindowState == WindowState.Minimized) WindowState = _isFullscreen ? WindowState.Maximized : _stateBeforeMinimize;
    }

    /// <summary>各モニターの作業領域（WPF の論理単位）。</summary>
    private static List<WindowBounds> GetWorkAreas()
    {
        // WinForms の Screen は物理ピクセルなので、メインモニターの作業領域どうしの比で論理単位に直す
        // （このアプリはシステム DPI 対応なので、全モニターで同じ比になる）
        var primary = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea;
        var wpfArea = SystemParameters.WorkArea;
        var scale = primary is { Width: > 0 } p && wpfArea.Width > 0 ? p.Width / wpfArea.Width : 1;
        return System.Windows.Forms.Screen.AllScreens
            .Select(s => s.WorkingArea)
            .Select(r => new WindowBounds(r.Left / scale, r.Top / scale, r.Width / scale, r.Height / scale))
            .ToList();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedSession)) OpenSelectedVideo();
        else if (e.PropertyName == nameof(MainViewModel.IsStatsView)) ApplyStatsView();
        else if (e.PropertyName is nameof(MainViewModel.IsLeftPaneCollapsed) or nameof(MainViewModel.IsRightPaneCollapsed)) ApplyPaneLayout();
    }

    private void OnToggleLeftPane(object sender, RoutedEventArgs e) => _vm.IsLeftPaneCollapsed = !_vm.IsLeftPaneCollapsed;

    // 狭いときに開閉しても、保存する折りたたみの設定は変えない（広くしたときは設定どおりに戻す）
    private void OnToggleRightPane(object sender, RoutedEventArgs e)
    {
        if (RightPanel.Visibility == Visibility.Visible)
        {
            if (_isNarrow) { _showRightWhileNarrow = false; ApplyPaneLayout(); }
            else _vm.IsRightPaneCollapsed = true;
        }
        else
        {
            if (_isNarrow) _showRightWhileNarrow = true;
            if (_vm.IsRightPaneCollapsed) _vm.IsRightPaneCollapsed = false;
            else ApplyPaneLayout();
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyPaneLayout();
    }

    /// <summary>左右のペインの表示と列の幅を、全画面かどうか・折りたたみの状態・ウィンドウの幅に合わせる。</summary>
    private void ApplyPaneLayout()
    {
        var showLeft = !_isFullscreen && !_vm.IsLeftPaneCollapsed;
        // 全画面のあいだは幅が変わっても判定し直さない（戻したときに元の状態にする）
        if (!_isFullscreen && Root.ActualWidth > 0)
        {
            var center = Root.ActualWidth - (showLeft ? LeftPaneWidth + PaneGap : 0) - (RightPaneWidth + PaneGap);
            _isNarrow = center < MinCenterWidthWithRightPane;
            if (!_isNarrow) _showRightWhileNarrow = false;
        }
        var showRight = !_isFullscreen && !_vm.IsRightPaneCollapsed && (!_isNarrow || _showRightWhileNarrow);
        LeftPanel.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
        RightPanel.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        LeftColumn.Width = new GridLength(showLeft ? LeftPaneWidth : 0);
        RightColumn.Width = new GridLength(showRight ? RightPaneWidth : 0);
        LeftGap.Width = new GridLength(showLeft ? PaneGap : 0);
        RightGap.Width = new GridLength(showRight ? PaneGap : 0);
        LeftPaneButton.ToolTip = _vm.IsLeftPaneCollapsed ? "試合一覧を表示" : "試合一覧を折りたたむ";
        RightPaneButton.ToolTip = showRight ? "イベントを折りたたむ"
            : _isNarrow && !_vm.IsRightPaneCollapsed ? "イベントを表示（ウィンドウが狭いので折りたたんでいます）"
            : "イベントを表示";
    }

    private void OnControlsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyControlsLayout();
    }

    /// <summary>
    /// 操作行が 1 行に収まらないときは「時刻補正」の文字を隠し、それでも収まらなければ右側（音量・全画面・時刻補正）を 2 段目に回す。
    /// </summary>
    private void ApplyControlsLayout()
    {
        var width = Controls.ActualWidth;
        if (width <= 0) return;

        OffsetLabel.Visibility = Visibility.Visible;
        var fits = ControlsFitInOneRow(width);
        if (!fits)
        {
            OffsetLabel.Visibility = Visibility.Collapsed;
            fits = ControlsFitInOneRow(width);
        }
        Grid.SetRow(SideControls, fits ? 0 : 1);
        Grid.SetColumn(SideControls, fits ? 1 : 0);
        Grid.SetColumnSpan(SideControls, fits ? 1 : 2);
        SideControls.Margin = fits ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
    }

    private bool ControlsFitInOneRow(double width)
    {
        // 列の幅に縛られない本来の幅を測る（このあとのレイアウトで列の幅に合わせて測り直される）
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        PlaybackControls.Measure(unbounded);
        SideControls.Measure(unbounded);
        return PlaybackControls.DesiredSize.Width + 12 + SideControls.DesiredSize.Width <= width;
    }

    /// <summary>中央を動画とスタッツで切り替え、右の列もイベント一覧とラウンドの詳細で切り替える。</summary>
    private void ApplyStatsView()
    {
        var stats = _vm.IsStatsView;
        if (stats) Pause();
        var video = stats ? Visibility.Collapsed : Visibility.Visible;
        var other = stats ? Visibility.Visible : Visibility.Collapsed;
        VideoFrame.Visibility = TimelinePanel.Visibility = Controls.Visibility = EventsPane.Visibility = HeaderScore.Visibility = video;
        StatsPanel.Visibility = RoundPane.Visibility = HeaderResult.Visibility = other;
        VideoTab.IsChecked = !stats;
        StatsTab.IsChecked = stats;
    }

    private void OnViewTabChecked(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) _vm.IsStatsView = sender == StatsTab;
    }

    private void OnRoundEventClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is RoundEventItemViewModel item)
            _vm.PlayRoundEventCommand.Execute(item);
    }

    private void OpenSelectedVideo()
    {
        _restoreAfterOpen = null;
        Pause();
        Player.Close();
        SetDuration(TimeSpan.Zero);

        var session = _vm.SelectedSession;
        if (session is null)
        {
            PlayerMessage.Text = "録画がありません";
            return;
        }
        if (!session.HasVideo)
        {
            PlayerMessage.Text = "動画ファイルが見つかりません";
            return;
        }

        PlayerMessage.Text = "";
        _playedSinceOpen = false;
        Player.Source = new Uri(session.VideoPath);
        // 先頭フレームを表示するため一度再生して止める
        Player.Play();
        Player.Pause();
    }

    private void SetDuration(TimeSpan duration)
    {
        _duration = duration;
        Timeline.Duration = duration;
        DurationLabel.Text = duration.ToString(@"mm\:ss");
        TotalRun.Text = $"/ {duration:mm\\:ss}";
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        SetDuration(Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan : TimeSpan.Zero);
        ApplySpeed(CurrentSpeed());
        UpdatePosition();

        if (_restoreAfterOpen is { } restore)
        {
            _restoreAfterOpen = null;
            Seek(restore.Position);
            if (restore.Playing) Play();
        }
    }

    /// <summary>
    /// 試合の動画ファイルを置き換える。開いている動画なら、いったん閉じて置き換え、同じ位置から開き直す。
    /// </summary>
    public async Task ReplaceVideoAsync(string directory, Func<Task> replace)
    {
        var session = _vm.SelectedSession;
        if (session is null || Player.Source is null ||
            !string.Equals(session.Session.Directory, directory, StringComparison.OrdinalIgnoreCase))
        {
            await replace();
            return;
        }

        var restore = (Player.Position, _isPlaying);
        Pause();
        Player.Close();
        Player.Source = null;
        try
        {
            await replace();
        }
        finally
        {
            // 置き換えている間に別の試合を選んでいれば、そちらがもう開いている
            if (_vm.SelectedSession == session)
            {
                OpenSelectedVideo();
                _restoreAfterOpen = restore;
            }
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e) => Pause();

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e) =>
        PlayerMessage.Text = $"再生できません: {e.ErrorException.Message}";

    private void UpdatePosition()
    {
        // ドラッグ中はつまみをマウスに合わせたままにする（シークが追いつく前の古い位置で戻さない）
        if (_isScrubbing) return;
        ShowPosition(Player.Position);
    }

    private void ShowPosition(TimeSpan pos)
    {
        Timeline.Position = pos;
        PositionRun.Text = pos.ToString(@"mm\:ss");
        ShowPlayingEvent(pos);
    }

    /// <summary>イベント一覧で再生中のイベントを示し、変わったらそこまでスクロールする。</summary>
    private void ShowPlayingEvent(TimeSpan pos)
    {
        // 一覧にマウスを乗せている間は、スクロールして読んでいる位置を動かさない
        if (_vm.UpdatePlayback(pos, _duration) && !EventList.IsMouseOver &&
            _vm.Events.FirstOrDefault(e => e.IsCurrent) is { } playing)
            EventList.ScrollIntoView(playing);
    }

    private void Seek(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (_duration > TimeSpan.Zero && t > _duration) t = _duration;
        Player.Position = t;
        ShowPosition(t);
    }

    private void OnTimelineDragStarted()
    {
        _isScrubbing = true;
        _resumeAfterScrub = _isPlaying;
        if (_isPlaying) Pause();
    }

    private void OnTimelineSeek(TimeSpan t)
    {
        if (!_isScrubbing)
        {
            Seek(t);
            return;
        }

        PositionRun.Text = t.ToString(@"mm\:ss");
        ShowPlayingEvent(t);
        _pendingScrub = t;
        // 前のシークから間隔が空いていればすぐ出し、そうでなければタイマーで最新の位置だけ出す
        if (!_scrubTimer.IsEnabled)
        {
            FlushScrub();
            _scrubTimer.Start();
        }
    }

    private void FlushScrub()
    {
        if (_pendingScrub is not { } t)
        {
            _scrubTimer.Stop();
            return;
        }
        _pendingScrub = null;
        Player.Position = t;
    }

    private void OnTimelineDragCompleted(TimeSpan t)
    {
        _scrubTimer.Stop();
        _pendingScrub = null;
        _isScrubbing = false;
        Seek(t);
        if (_resumeAfterScrub) Play();
    }

    private void Play()
    {
        if (Player.Source is null) return;
        // 開いた直後の最初の再生は、それまでのシークを無視して先頭から始まるので、位置を設定し直す
        var position = Player.Position;
        Player.Play();
        if (!_playedSinceOpen)
        {
            _playedSinceOpen = true;
            Player.Position = position;
        }
        _isPlaying = true;
        PlayGlyph.Text = PauseGlyphText;
    }

    private void Pause()
    {
        Player.Pause();
        _isPlaying = false;
        PlayGlyph.Text = PlayGlyphText;
    }

    public void PauseVideo() => Pause();

    private void TogglePlay()
    {
        if (_isPlaying) Pause(); else Play();
    }

    private void JumpToEvent(EventItemViewModel? item)
    {
        if (item is null) return;
        EventList.SelectedItem = item;
        EventList.ScrollIntoView(item);
        _vm.JumpToCommand.Execute(item);
    }

    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();
    private void OnVideoClick(object sender, MouseButtonEventArgs e)
    {
        // ダブルクリックで全画面の切り替え
        if (e.ClickCount == 2) ToggleFullscreen(); else TogglePlay();
    }
    private void OnNextEvent(object sender, RoutedEventArgs e) => JumpToEvent(_vm.NextEvent(Player.Position));
    private void OnPreviousEvent(object sender, RoutedEventArgs e) => JumpToEvent(_vm.PreviousEvent(Player.Position));
    private void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void OnClipStart(object sender, RoutedEventArgs e) => _vm.SetClipStart(Player.Position);
    private void OnClipEnd(object sender, RoutedEventArgs e) => _vm.SetClipEnd(Player.Position);

    private void OnEventClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is EventItemViewModel item)
            JumpToEvent(item);
    }

    // 動画の角を枠に合わせて丸める
    private void OnVideoFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var radius = _isFullscreen ? 0 : 9;
        VideoClip.Clip = new RectangleGeometry(new Rect(0, 0, VideoClip.ActualWidth, VideoClip.ActualHeight), radius, radius);
    }

    private void OnSpeedChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Player is not null)
            ApplySpeed(double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture));
    }

    private double CurrentSpeed() =>
        SpeedGroup.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) is { Tag: string tag }
            ? double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture)
            : 1;

    // SpeedRatio を設定すると直前のシークが打ち消されるので、変わったときだけ設定する
    private void ApplySpeed(double speed)
    {
        if (Player.SpeedRatio != speed) Player.SpeedRatio = speed;
    }

    /// <summary>動画・タイムライン・操作だけを画面いっぱいに表示する。</summary>
    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        Header.Visibility = _isFullscreen ? Visibility.Collapsed : Visibility.Visible;
        ApplyPaneLayout();
        Root.Margin = new Thickness(_isFullscreen ? 0 : 16);
        VideoFrame.CornerRadius = new CornerRadius(_isFullscreen ? 0 : 10);
        VideoFrame.BorderThickness = new Thickness(_isFullscreen ? 0 : 1);
        TimelinePanel.Margin = new Thickness(_isFullscreen ? 12 : 0, 12, _isFullscreen ? 12 : 0, 0);
        Controls.Margin = new Thickness(_isFullscreen ? 12 : 0, 12, _isFullscreen ? 12 : 0, _isFullscreen ? 12 : 0);
        FullscreenGlyph.Text = _isFullscreen ? ExitFullscreenGlyphText : FullscreenGlyphText;
        FullscreenButton.ToolTip = _isFullscreen ? "全画面を終了 (F / Esc)" : "全画面 (F)";

        if (_isFullscreen)
        {
            _restoreState = WindowState;
            _restoreStyle = WindowStyle;
            _restoreResize = ResizeMode;
            // 最大化したままだとタスクバーが残るので、一度戻してから枠なしで最大化する
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _restoreStyle;
            ResizeMode = _restoreResize;
            WindowState = _restoreState;
        }
    }

    // 右クリックした試合・イベントを選んでからメニューを出す
    private void OnListRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement((ItemsControl)sender, (DependencyObject)e.OriginalSource) is ListBoxItem item)
            item.IsSelected = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 更新後の変更点を出している間は Enter / Esc で閉じるだけ
        if (_vm.IsReleaseNotesOpen)
        {
            if (e.Key is Key.Enter or Key.Escape) _vm.CloseReleaseNotesCommand.Execute(null);
            e.Handled = true;
            return;
        }
        // 削除の確認中は Enter / Esc だけ受け付ける
        if (_vm.DeleteCandidate is not null)
        {
            if (e.Key == Key.Enter) _vm.ConfirmDeleteCommand.Execute(null);
            else if (e.Key == Key.Escape) _vm.CancelDeleteCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // スタッツを出している間は、ラウンドの選択と再生・削除・切り替えだけ
        if (_vm.IsStatsView)
        {
            switch (e.Key)
            {
                case Key.Left: _vm.Stats?.MoveRound(-1); break;
                case Key.Right: _vm.Stats?.MoveRound(1); break;
                case Key.Enter: _vm.PlayRoundCommand.Execute(_vm.Stats?.SelectedRound); break;
                case Key.S or Key.Escape: _vm.IsStatsView = false; break;
                case Key.Delete: _vm.RequestDeleteCommand.Execute(null); break;
                default: return;
            }
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.S when !_isFullscreen: _vm.IsStatsView = true; break;
            case Key.Space: TogglePlay(); break;
            case Key.Left: Seek(Player.Position - TimeSpan.FromSeconds(5)); break;
            case Key.Right: Seek(Player.Position + TimeSpan.FromSeconds(5)); break;
            case Key.OemComma: Seek(Player.Position - TimeSpan.FromMilliseconds(100)); break;
            case Key.OemPeriod: Seek(Player.Position + TimeSpan.FromMilliseconds(100)); break;
            case Key.Up: _vm.Volume = Math.Min(1, _vm.Volume + 0.1); break;
            case Key.Down: _vm.Volume = Math.Max(0, _vm.Volume - 0.1); break;
            case Key.M: _vm.ToggleMuteCommand.Execute(null); break;
            case Key.F: ToggleFullscreen(); break;
            case Key.Escape when _isFullscreen: ToggleFullscreen(); break;
            case Key.N: JumpToEvent(_vm.NextEvent(Player.Position)); break;
            case Key.P: JumpToEvent(_vm.PreviousEvent(Player.Position)); break;
            case Key.I: _vm.SetClipStart(Player.Position); break;
            case Key.O: _vm.SetClipEnd(Player.Position); break;
            case Key.Delete: _vm.RequestDeleteCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
