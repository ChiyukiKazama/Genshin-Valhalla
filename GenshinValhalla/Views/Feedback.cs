using Microsoft.UI.Xaml.Media.Animation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private Storyboard? noticeAnimation;
    private bool noticeHovered, noticeFocused;
    private readonly Queue<string> pendingErrors = new();
    private string? activeError;
    private (string Message,InfoBarSeverity Severity)? pendingNotice;
    internal const string CancellingTask = "正在取消，请等待当前步骤结束…";

    private void ConfigureFeedback()
    {
        Cancel.Click += (_,_)=>
        {
            if (operation is not { IsCancellationRequested:false } stop) return;
            Cancel.IsEnabled=false;
            TaskStatus.Text=CancellingTask;
            Bar.IsIndeterminate=true;
            DownloadDetails.Visibility=Visibility.Collapsed;
            stop.Cancel();
        };
        DownloadDetails.Click+=(_,_)=>
        {
            var expanded=DownloadDetails.IsChecked==true;
            DetailArrow.Glyph=expanded ? "\uE70E" : "\uE70D";
            DownloadSummary.Visibility=Show(expanded);
        };
        StartGroup.SizeChanged += (_,_) => PositionFeedback();
        HomeWidgets.SizeChanged += (_,_) => PositionFeedback();
        Feedback.SizeChanged += (_,_) => PositionFeedback();
        Dismiss.Click += (_,_) => DismissNotice();
        noticeTimer.Tick += (_,_) => { if (activeError==null) DismissNotice(); };
        Notice.PointerEntered += (_,_) => { noticeHovered = true; UpdateNoticeTimer(); };
        Notice.PointerExited += (_,_) => { noticeHovered = false; UpdateNoticeTimer(); };
        Notice.GotFocus += (_,_) => { noticeFocused = true; UpdateNoticeTimer(); };
        Notice.LostFocus += (_,_) => { noticeFocused = false; UpdateNoticeTimer(); };
        Closed += (_,_) => noticeTimer.Stop();
    }

    private void PositionFeedback()
    {
        if (page != 0)
        {
            Feedback.Margin = new Thickness(0,0,24,24);
            return;
        }

        // Use the gap between the home cards so a preset change leaves the next preset clickable.
        var edge = StartGroup.Margin;
        double right = edge.Right + Math.Max(StartGroup.ActualWidth,HomeWidgets.ActualWidth) + 16;
        double left = HomeLeft.Margin.Bottom >= edge.Bottom + Feedback.ActualHeight + 12
            ? 0 : HomeLeft.Margin.Left + HomeLeft.Width;
        if (Scene.ActualWidth - left - right >= Feedback.ActualWidth + 16)
        {
            Feedback.Margin = new Thickness(0,0,right,edge.Bottom);
            return;
        }

        double bottom = edge.Bottom + StartGroup.ActualHeight + 16;
        double aboveWidgets = HomeWidgets.Margin.Bottom + HomeWidgets.ActualHeight + 16;
        if (HomeWidgets.Visibility == Visibility.Visible && aboveWidgets + Feedback.ActualHeight <= Scene.ActualHeight)
            bottom = Math.Max(bottom,aboveWidgets);
        Feedback.Margin = new Thickness(0,0,edge.Right,bottom);
    }

    private (string Axis, double Distance) FeedbackSlide =>
        page == 0 ? ("TranslateY", 64) : ("TranslateX", 380);

    private Storyboard? EnterFeedback(Border card, CompositeTransform offset)
    {
        static CircleEase Ease() => new() { EasingMode = EasingMode.EaseOut };
        var (axis,distance) = FeedbackSlide;
        return Motion.Play(
            Motion.Tween(offset, axis, distance, 0, 300, Ease()),
            Motion.Tween(card, "Opacity", 0, 1, 300, Ease()),
            Motion.Tween(offset, "ScaleX", .8, 1, 350, Ease()),
            Motion.Tween(offset, "ScaleY", .8, 1, 350, Ease()));
    }

    private void UpdateNoticeTimer()
    {
        noticeTimer.Stop();
        if (Notice.Visibility == Visibility.Visible && NoticeError.Visibility != Visibility.Visible &&
            !noticeHovered && !noticeFocused)
            noticeTimer.Start();
    }

    private void ShowNotice(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        if (IsExiting) return;
        // Keep each distinct error until acknowledged. Only the latest routine update matters.
        if (activeError!=null)
        {
            if (severity!=InfoBarSeverity.Error) pendingNotice=(message,severity);
            else if (message!=activeError && !pendingErrors.Contains(message)) pendingErrors.Enqueue(message);
            return;
        }
        if (severity==InfoBarSeverity.Error) activeError=message;
        bool entering = Notice.Visibility != Visibility.Visible || Notice.Opacity < 1;
        noticeAnimation?.Stop();
        noticeAnimation = null;
        NoticeInfo.Visibility = Show(severity == InfoBarSeverity.Informational);
        NoticeSuccess.Visibility = Show(severity == InfoBarSeverity.Success);
        NoticeError.Visibility = Show(severity == InfoBarSeverity.Error);
        Status.Text = message;
        Notice.Opacity = 1;
        Notice.Visibility = Visibility.Visible;
        if (entering && Root.IsLoaded) noticeAnimation = EnterFeedback(Notice, NoticeOffset);
        UpdateNoticeTimer();
    }

    private void DismissNotice()
    {
        noticeTimer.Stop();
        activeError=null;
        if (pendingErrors.TryDequeue(out var error))
        {
            ShowNotice(error,InfoBarSeverity.Error);
            return;
        }
        if (pendingNotice is { } next)
        {
            pendingNotice=null;
            ShowNotice(next.Message,next.Severity);
            return;
        }
        noticeAnimation?.Stop();
        Notice.Opacity = 0;
        void Hide()
        {
            Notice.Visibility = Visibility.Collapsed;
            noticeHovered = noticeFocused = false;
        }
        var (axis,distance) = FeedbackSlide;
        var fade = noticeAnimation = Motion.Play(
            Motion.Tween(NoticeOffset, axis, 0, distance, 300, new CircleEase { EasingMode = EasingMode.EaseIn }),
            Motion.Tween(Notice, "Opacity", 1, 0, 300, new CircleEase { EasingMode = EasingMode.EaseIn }));
        if (fade == null) Hide();
        else fade.Completed += (_,_) => { if (noticeAnimation == fade) Hide(); };
    }
}
