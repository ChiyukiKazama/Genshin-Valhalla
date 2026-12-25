/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Drawing;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace GenshinValhalla.Views;

public sealed partial class MiyousheQrWindow : Window
{
    private readonly MainWindow _owner;
    private readonly Session _account;
    private bool CorrectAccount() => !_closed && _owner.IsActiveLogin(_account);
    private readonly MiyousheQrLoginService _login = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly FrameworkElement? _launcherRoot;
    private ScreenScanRegionIndicator? _indicator;
    private Color _accentColor;
    private CancellationTokenSource? _scanCts;
    private MiyousheLoginQr? _pending;
    private Rectangle? _region;
    private bool _closed;
    private bool _busy;
    private bool _confirming;
    private bool _restoreMainWindow;
    private bool _scanSucceeded;
    private bool _stopAfterLogin;
    private int _confirmedCount;
    private bool _uncertainAuthorization;
    private bool _scanFailureWasConfirmation;
    private bool _scanHadFailure;
    private bool IsScanning => _scanCts != null;

    internal MiyousheQrWindow(MainWindow owner, Session account)
    {
        _owner = owner;
        _account = account;
        InitializeComponent();
        _launcherRoot = owner.Content as FrameworkElement;
        if (_launcherRoot != null) _launcherRoot.ActualThemeChanged += LauncherThemeChanged;
        ApplyLauncherTheme();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        MainWindow.SetWindowIcon(this);
        var area = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = _launcherRoot?.XamlRoot?.RasterizationScale ?? 1;
        int width = Math.Min(area.Width, (int)(580 * scale));
        int height = Math.Min(area.Height, (int)(650 * scale));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        UpdateAccountLabel(account);
        RefreshAccount();
        Closed += (_, _) =>
        {
            _closed = true;
            if (_launcherRoot != null) _launcherRoot.ActualThemeChanged -= LauncherThemeChanged;
            _pending = null;
            _lifetime.Cancel();
            RestoreMainWindow();
            _login.Dispose();
        };
    }

    private void LauncherThemeChanged(FrameworkElement sender, object args) => ApplyLauncherTheme();

    internal void ApplyLauncherTheme()
    {
        if (_closed) return;

        var accent = _owner.AccentColor;
        _accentColor = Color.FromArgb(255, accent.R, accent.G, accent.B);
        _indicator?.SetAccentColor(_accentColor);
        var theme = _launcherRoot?.ActualTheme ?? ElementTheme.Default;
        if (theme == ElementTheme.Default)
            theme = Application.Current.RequestedTheme == ApplicationTheme.Dark
                ? ElementTheme.Dark
                : ElementTheme.Light;
        ScanRootGrid.RequestedTheme = theme;

        var color = theme == ElementTheme.Dark
            ? Windows.UI.Color.FromArgb(255, 32, 32, 32)
            : Windows.UI.Color.FromArgb(255, 243, 243, 243);
        ScanRootGrid.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor =
            theme == ElementTheme.Dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        AppWindow.TitleBar.ButtonInactiveForegroundColor =
            theme == ElementTheme.Dark ? Microsoft.UI.Colors.LightGray : Microsoft.UI.Colors.Gray;
    }

    internal void UpdateAccountLabel(Session user) =>
        AccountText.Text = user.Current == null ? user.Display : $"{user.Current.Nickname} · {user.Identity}";

    private bool RefreshAccount()
    {
        if (CorrectAccount() && MiyousheQrLoginService.CanConfirm(_account)) return true;

        CaptureButton.IsEnabled = ContinuousButton.IsEnabled = false;
        AutoConfirmCheckBox.IsEnabled = StopAfterLoginCheckBox.IsEnabled = false;
        ShowStatus(CorrectAccount() ? "MiyousheQr_CredentialsMissing" : "MiyousheQr_AccountChanged", InfoBarSeverity.Warning);
        return false;
    }

    private async void Capture_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || IsScanning || !RefreshAccount()) return;
        bool automatic = AutoConfirmCheckBox.IsChecked == true;
        bool attemptedConfirmation = false;
        ResetTarget();
        SetBusy(true);
        try
        {
            using var selection = await SelectRegionAsync(false, _lifetime.Token);
            if (selection == null)
            {
                ShowStatus("MiyousheQr_Cancelled", InfoBarSeverity.Informational);
                return;
            }

            _region = selection.Bounds;
            ShowStatus("MiyousheQr_Recognizing", InfoBarSeverity.Informational);
            var decoded = await Task.Run(() => ScreenQrDecoder.DecodeRegions(selection.Image), _lifetime.Token);
            if (decoded.Length == 0) throw new MiyousheQrException("MiyousheQr_NotFound");
            var selected = await ChooseCodeAsync(selection.Image, selection.Bounds, decoded, _lifetime.Token);
            if (selected == null)
            {
                ShowStatus("MiyousheQr_Cancelled", InfoBarSeverity.Informational);
                return;
            }

            if (!MiyousheLoginQr.TryParse(selected.Text, out var qr))
                throw new MiyousheQrException("MiyousheQr_Unsupported");
            await PrepareCodeAsync(qr!, _lifetime.Token);
            if (automatic)
            {
                attemptedConfirmation = true;
                await AuthorizePendingAsync(_lifetime.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
                ShowStatus(attemptedConfirmation ? "MiyousheQr_ResultUnknown" : "MiyousheQr_HttpError",
                    InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            ShowError(ex, attemptedConfirmation);
        }
        finally
        {
            if (!_closed) SetBusy(false);
        }
    }

    private async void Continuous_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts != null)
        {
            _scanCts.Cancel();
            ResetTarget();
            UpdateControls();
            return;
        }

        if (_busy || !RefreshAccount()) return;
        bool automatic = AutoConfirmCheckBox.IsChecked == true;
        ResetTarget();
        _stopAfterLogin = StopAfterLoginCheckBox.IsChecked == true;
        _scanSucceeded = false;
        _confirmedCount = 0;
        _uncertainAuthorization = false;
        _scanFailureWasConfirmation = false;
        _scanHadFailure = false;
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scanCts = scanCts;
        SetBusy(true);
        try
        {
            using var selection = await SelectRegionAsync(true, scanCts.Token);
            if (selection == null)
            {
                ShowStatus("MiyousheQr_Cancelled", InfoBarSeverity.Informational);
                return;
            }

            _region = selection.Bounds;
            EnsureCurrentAccount();
            MoveOutsideRegion(selection.Bounds);
            bool firstFrame = true;
            await using var indicator =
                await ScreenScanRegionIndicator.ShowAsync(_region.Value, scanCts.Token, _accentColor);
            _indicator = indicator;
            SetBusy(false);
            ShowScanningStatus();
            await ContinuousQrScanService.ScanAsync(
                async token =>
                {
                    using var frame = firstFrame ? selection.TakeImage() : await Task.Run(
                        () => ScreenRegionCaptureService.CaptureRegion(_region.Value), token);
                    firstFrame = false;
                    var decoded = await Task.Run(() => ScreenQrDecoder.DecodeRegions(frame), token);
                    var selected = await ChooseCodeAsync(frame, _region.Value, decoded, token);
                    if (decoded.Length > 1 && selected == null) scanCts.Cancel();
                    return selected == null ? [] : [selected.Text];
                },
                async (qr, token) =>
                {
                    SetBusy(true);
                    _scanFailureWasConfirmation = false;
                    try
                    {
                        await PrepareCodeAsync(qr, token);
                        if (automatic)
                        {
                            _scanFailureWasConfirmation = true;
                            await AuthorizePendingAsync(token);
                        }
                    }
                    catch (MiyousheQrException ex) when
                        (ex.ResourceKey is "MiyousheQr_Expired" or "MiyousheQr_Rejected")
                    {
                        ShowError(ex, false);
                        if (ex.Code == -100) throw;
                    }
                    finally
                    {
                        if (!_closed) SetBusy(false);
                    }
                },
                () => _busy || _pending != null,
                CorrectAccount,
                key => ShowStatus(key, InfoBarSeverity.Warning), scanCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!_closed && !_scanHadFailure)
            {
                string key = !CorrectAccount() ? "MiyousheQr_AccountChanged"
                    : _scanSucceeded ? "MiyousheQr_Success"
                    : _confirming || _uncertainAuthorization ? "MiyousheQr_ResultUnknown"
                    : scanCts.IsCancellationRequested ? "MiyousheQr_Stopped" : "MiyousheQr_HttpError";
                ShowStatus(key, key == "MiyousheQr_Success" ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex, _scanFailureWasConfirmation);
        }
        finally
        {
            _indicator = null;
            _scanCts = null;
            ResetTarget();
            RestoreMainWindow();
            if (!_closed)
            {
                if (_confirming) UpdateControls();
                else SetBusy(false);
            }
        }
    }

    private async Task<ScreenQrDetection?> ChooseCodeAsync(Bitmap frame, Rectangle bounds,
        ScreenQrDetection[] codes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureCurrentAccount();
        if (codes.Length == 0) return null;
        if (codes.Length == 1) return codes[0];
        ShowStatus("MiyousheQr_Multiple", InfoBarSeverity.Informational);
        var selected = await ScreenQrChoiceService.ChooseAsync(frame, bounds, codes, token, _accentColor);
        token.ThrowIfCancellationRequested();
        EnsureCurrentAccount();
        if (!_closed) Activate();
        return selected;
    }

    private async Task<ScreenRegionSelection?> SelectRegionAsync(bool keepMainHidden, CancellationToken token)
    {
        HideMainWindow();
        try
        {
            AppWindow.Hide();
            await Task.Delay(250, token);
            return await ScreenRegionCaptureService.CaptureAsync("MiyousheQr_SelectionHint".GetLocalized(), token,
                _accentColor);
        }
        finally
        {
            if (!keepMainHidden) RestoreMainWindow();
            if (!_closed)
            {
                AppWindow.Show();
                Activate();
            }
        }
    }

    // Keep the QR visible on later frames when the scan window returns to the desktop.
    private void MoveOutsideRegion(Rectangle bounds)
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        if (!bounds.IntersectsWith(new Rectangle(pos.X, pos.Y, size.Width, size.Height))) return;
        const int gap = 8;
        if (bounds.Right + gap + size.Width <= area.X + area.Width)
            pos.X = bounds.Right + gap;
        else if (bounds.Left - gap - size.Width >= area.X)
            pos.X = bounds.Left - gap - size.Width;
        else if (bounds.Bottom + gap + size.Height <= area.Y + area.Height)
            pos.Y = bounds.Bottom + gap;
        else if (bounds.Top - gap - size.Height >= area.Y)
            pos.Y = bounds.Top - gap - size.Height;
        else return;
        AppWindow.Move(pos);
    }

    private async Task PrepareCodeAsync(MiyousheLoginQr qr, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureCurrentAccount();
        var prepared = await _login.PrepareAsync(qr, token);
        token.ThrowIfCancellationRequested();
        EnsureCurrentAccount();
        if (_closed) return;
        _pending = prepared;
        TargetText.Text = qr.TargetKey.GetLocalized();
        TargetPanel.Visibility = Visibility.Visible;
        ShowStatus("MiyousheQr_Ready", InfoBarSeverity.Informational);
        UpdateControls();
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _pending == null) return;
        var token = _scanCts?.Token ?? _lifetime.Token;
        SetBusy(true);
        try
        {
            await AuthorizePendingAsync(token);
        }
        catch (Exception ex)
        {
            _scanHadFailure = IsScanning;
            ShowError(ex, true);
            _scanCts?.Cancel();
        }
        finally
        {
            if (!_closed) SetBusy(false);
        }
    }

    private async Task AuthorizePendingAsync(CancellationToken token)
    {
        var pending = _pending;
        if (pending == null) return;
        _pending = null;
        _confirming = true;
        UpdateControls();
        ShowStatus("MiyousheQr_Confirming", InfoBarSeverity.Informational);
        try
        {
            token.ThrowIfCancellationRequested();
            EnsureCurrentAccount();
            await _login.ConfirmAsync(pending, _account, CorrectAccount, token);
            _confirmedCount++;
            ShowStatus("MiyousheQr_Success", InfoBarSeverity.Success);
            ResetTarget();
            if (IsScanning && _stopAfterLogin)
            {
                _scanSucceeded = true;
                _scanCts?.Cancel();
            }
            else if (IsScanning) ShowScanningStatus();
        }
        catch (OperationCanceledException)
        {
            _uncertainAuthorization = true;
            if (!_closed) ShowStatus("MiyousheQr_ResultUnknown", InfoBarSeverity.Warning);
            _scanCts?.Cancel();
            throw;
        }
        catch (Exception ex)
        {
            if (ex is not MiyousheQrException) _uncertainAuthorization = true;
            throw;
        }
        finally
        {
            _confirming = false;
        }
    }

    private void HideMainWindow()
    {
        if (!_owner.AppWindow.IsVisible) return;
        _restoreMainWindow = true;
        _owner.AppWindow.Hide();
    }

    private void RestoreMainWindow()
    {
        if (!_restoreMainWindow) return;
        _restoreMainWindow = false;
        if (!_owner.IsExiting) _owner.AppWindow.Show();
    }

    private void EnsureCurrentAccount()
    {
        if (!CorrectAccount())
            throw new MiyousheQrException("MiyousheQr_AccountChanged");
    }

    private void ResetTarget()
    {
        _pending = null;
        if (_closed) return;
        TargetPanel.Visibility = Visibility.Collapsed;
        ConfirmButton.IsEnabled = false;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (!_closed) UpdateControls();
    }

    private void UpdateControls()
    {
        bool scanning = IsScanning;
        Progress.IsActive = _busy || scanning;
        Progress.Visibility = _busy || scanning ? Visibility.Visible : Visibility.Collapsed;
        CaptureButton.IsEnabled = !_busy && !scanning;
        ContinuousButton.IsEnabled = scanning ? !_scanCts!.IsCancellationRequested : !_busy;
        ContinuousButton.Content = (scanning ? "MiyousheQr_Stop" : "MiyousheQr_Continuous").GetLocalized();
        AutoConfirmCheckBox.IsEnabled = !_busy && !scanning && _pending == null;
        StopAfterLoginCheckBox.IsEnabled = !_busy && !scanning && _pending == null;
        ConfirmButton.IsEnabled = !_busy && _pending != null;
    }

    private void ShowScanningStatus()
    {
        ShowStatus("MiyousheQr_Scanning", InfoBarSeverity.Informational);
        if (!_closed) Status.Message = string.Format("MiyousheQr_Scanning".GetLocalized(), _confirmedCount);
    }

    private void ShowStatus(string key, InfoBarSeverity severity)
    {
        if (_closed) return;
        Status.Message = key.GetLocalized();
        Status.Severity = severity;
        Status.IsOpen = true;
    }

    private void ShowError(Exception ex, bool confirming)
    {
        if (_closed) return;
        ResetTarget();
        string key = ex is MiyousheQrException qrError ? qrError.ResourceKey
            : confirming ? "MiyousheQr_ResultUnknown"
            : ex is HttpRequestException or OperationCanceledException ? "MiyousheQr_HttpError"
            : ex is System.Text.Json.JsonException ? "MiyousheQr_ResponseError" : "MiyousheQr_CaptureFailed";
        ShowStatus(key, InfoBarSeverity.Error);
        if (ex is MiyousheQrException { Code: int code }) Status.Message += $" ({code})";
    }
}
