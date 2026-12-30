/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace GenshinValhalla.Views
{
    public sealed partial class AdvancedServerSwitchPage : Page
    {
        private string _gameDir = string.Empty;
        private Window? _parentWindow;
        private MainWindow _owner = null!;
        private bool _closed;
        private bool _verify;

        private CancellationTokenSource? _cts;
        private GameServerScheme? _currentScheme;

        private readonly GameServerDownloadMonitor _downloadMonitor = new();
        private readonly RemainingChunksTracker _remainingChunksTracker = new();
        private readonly DownloadSpeedChartController _chartController;

        public AdvancedServerSwitchPage()
        {
            InitializeComponent();
            _chartController = new DownloadSpeedChartController(SpeedGraphChart, _downloadMonitor);
            SpeedGraphChart.NoDataText = "SpeedGraph_NoData".GetLocalized();
            RemainingChunksList.ItemsSource = _remainingChunksTracker.Chunks;
        }

        internal void Attach(Window window, MainWindow owner, string gameDir, GameServerScheme? target)
        {
            _owner = owner;
            _gameDir = gameDir;
            _parentWindow = window;
            window.Closed += ParentWindow_Closed;
            window.AppWindow.Closing+=(_,args)=>
            {
                if (_cts==null || _finished) return;
                args.Cancel=true;
                if (_closePrompt==null && !_cts.IsCancellationRequested)
                    _promptTask=ConfirmCloseAsync(_cts);
            };
            _currentScheme = new GameServerConfigurationService().TryDetectCurrentScheme(_gameDir);
            _verify = target is null;
            if (_verify)
            {
                PageTitle.Text = "VerifyGame_Title".GetLocalized();
                PageTitle.FontSize = 24;
                OperationIcon.FontFamily = (FontFamily)Application.Current.Resources["FluentIconsFont"];
                OperationIcon.Glyph = "\uEAC8";
                OperationIcon.FontSize = 60;
                Warning.Text = "VerifyGame_Description".GetLocalized();
                Warning.MaxWidth = 400;
                StartBtn.Content = "VerifyGame_Start".GetLocalized();
                CurrentServerText.Visibility = TargetServerCombo.Visibility = ErrorNotice.Visibility = Visibility.Collapsed;
                return;
            }
            CurrentServerText.Text = _currentScheme is null
                ? "AdvancedServerSwitch_UnknownCurrent".GetLocalized()
                : string.Format("AdvancedServerSwitch_CurrentServer".GetLocalized(), _currentScheme.DisplayName);
            TargetServerCombo.ItemsSource = GameServerScheme.Selectable;
            TargetServerCombo.SelectedItem = target;
        }

        private bool _finished;
        private ContentDialog? _closePrompt;
        private Task? _promptTask;

        private async Task ConfirmCloseAsync(CancellationTokenSource stop)
        {
            var dialog=_closePrompt=new ContentDialog
            {
                XamlRoot=XamlRoot,RequestedTheme=RequestedTheme,
                Title=_verify ? "取消游戏校验？" : "取消转服？",
                Content="任务仍在进行。取消后请等待当前步骤结束。",
                PrimaryButtonText="取消任务",CloseButtonText="继续任务",
                DefaultButton=ContentDialogButton.Close
            };
            try
            {
                if (await dialog.ShowAsync()!=ContentDialogResult.Primary || _finished || _cts!=stop) return;
                RequestCancel();
            }
            finally { _closePrompt=null; }
        }

        private async void StartBtn_Click(object sender, RoutedEventArgs e)
        {
            var target = _verify ? _currentScheme : TargetServerCombo.SelectedItem as GameServerScheme;
            if (_currentScheme is null)
            {
                await ShowMessageAsync("AdvancedServerSwitch_UnknownCurrent".GetLocalized());
                return;
            }
            if (target is null)
            {
                await ShowMessageAsync("AdvancedServerSwitch_SelectTarget".GetLocalized());
                return;
            }

            if (_cts is not null)
            {
                return;
            }

            StartBtn.IsEnabled = false;
            TargetServerCombo.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressBar.IsIndeterminate = true;
            StatusText.Text = string.Empty;
            ProgressDetailText.Text = string.Empty;
            CancelBtn.IsEnabled = true;
            _chartController.Start();
            _remainingChunksTracker.Reset();
            RemainingCountText.Text = string.Format("AdvancedServerSwitch_RemainingChunks".GetLocalized(), 0);

            using var stop = new CancellationTokenSource();
            _cts = stop;
            _finished=false;
            var progress = new Progress<GameServerConversionProgress>(p =>
            {
                if (!_closed && _cts == stop && !stop.IsCancellationRequested) UpdateProgress(p);
            });

            try
            {
                try
                {
                    await _owner.RunClientMaintenanceAsync(_verify ? Operation.Repair : Operation.Convert, _gameDir, target, progress,
                        message => { if (!_closed && !stop.IsCancellationRequested) StatusText.Text = message; }, stop, _downloadMonitor);
                }
                finally
                {
                    _finished=true;
                    _closePrompt?.Hide();
                    if (_promptTask!=null) await _promptTask;
                    _promptTask=null;
                }
                if (_closed) return;
                _chartController.Stop();
                ProgressPanel.Visibility = Visibility.Collapsed;

                var successDialog = new ContentDialog
                {
                    Title = "AdvancedServerSwitch_Done".GetLocalized(),
                    Content = _verify ? "VerifyGame_Success".GetLocalized()
                        : string.Format("AdvancedServerSwitch_DoneMsg".GetLocalized(), target.DisplayName),
                    CloseButtonText = "OkBtn".GetLocalized(),
                    XamlRoot = XamlRoot
                };

                await successDialog.ShowAsync();

                _parentWindow?.Close();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                if (_closed) return;
                _chartController.SetPaused();
                ProgressPanel.Visibility = Visibility.Collapsed;
                await ShowMessageAsync("AdvancedServerSwitch_Cancelled".GetLocalized(), _parentWindow?.Title);
            }
            catch (Exception ex)
            {
                if (_closed) return;
                _chartController.SetFailed();
                ProgressPanel.Visibility = Visibility.Collapsed;
                await ShowMessageAsync(
                    _verify ? ex.Message : string.Format("AdvancedServerSwitch_FailedMsg".GetLocalized(), ex.Message),
                    (_verify ? "VerifyGame_Failed" : "AdvancedServerSwitch_FailedTitle").GetLocalized());
            }
            finally
            {
                _chartController.Stop();
                _cts = null;
                StartBtn.IsEnabled = true;
                TargetServerCombo.IsEnabled = true;
                CancelBtn.IsEnabled = false;
            }
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e) => RequestCancel();

        private void RequestCancel()
        {
            if (_finished || _cts is not { IsCancellationRequested:false } stop) return;
            CancelBtn.IsEnabled = false;
            StatusText.Text = MainWindow.CancellingTask;
            ProgressDetailText.Text = string.Empty;
            ProgressBar.IsIndeterminate = true;
            stop.Cancel();
        }

        private void ParentWindow_Closed(object sender, WindowEventArgs args)
        {
            _closed = true;
            _cts?.Cancel();
            _chartController.Stop();
            if (_parentWindow is not null)
            {
                _parentWindow.Closed -= ParentWindow_Closed;
            }
        }

        private void UpdateProgress(GameServerConversionProgress p)
        {
            _chartController.UpdateProgress(p);
            _remainingChunksTracker.Update(p);
            RemainingCountText.Text = string.Format("AdvancedServerSwitch_RemainingChunks".GetLocalized(),
                _remainingChunksTracker.Chunks.Count);

            StatusText.Text = p.ChunkName is null
                ? p.Stage
                : string.Format("AdvancedServerSwitch_Progress".GetLocalized(), p.DoneChunks, p.TotalChunks,
                    p.ChunkName);

            if (p.TotalChunks > 0)
            {
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Maximum = p.TotalChunks;
                ProgressBar.Value = p.DoneChunks;
                ProgressDetailText.Text = p.TotalBytes > 0
                    ? $"{p.DoneBytes / 1048576.0:F1} MB / {p.TotalBytes / 1048576.0:F1} MB ({p.Percent:F1}%)"
                    : $"{p.Percent:F1}%";
            }
            else
            {
                ProgressBar.IsIndeterminate = true;
                ProgressDetailText.Text = string.Empty;
            }
        }

        private async Task ShowMessageAsync(string message, string? title = null)
        {
            var dialog = new ContentDialog
            {
                Title = title ?? "ErrorTitle".GetLocalized(),
                Content = message,
                CloseButtonText = "OkBtn".GetLocalized(),
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }
    }
}
