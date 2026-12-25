/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private string MaintenanceDirectory()
    {
        string dir = profile.DirectoryPath;
        if (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException("Err_GamePathNotFound".GetLocalized());
        string config = Path.Combine(dir, "config.ini");
        if (!File.Exists(config))
            throw new FileNotFoundException(string.Format("Err_ConfigIniNotFound_Format".GetLocalized(), config));
        return dir;
    }

    private async Task SwitchServer()
    {
        if (operation != null)
        {
            if (maintenanceWindow == null) throw new InvalidOperationException("请先结束当前任务");
            maintenanceWindow.Activate();
            return;
        }
        maintenanceWindow?.Close();
        var dir = MaintenanceDirectory();
        bool global = File.Exists(Path.Combine(dir, "GenshinImpact.exe"));
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = "SwitchServerTitle".GetLocalized(),
            PrimaryButtonText = (global ? "Btn_SwitchToOfficialServer" : "Btn_SwitchToBiliServer").GetLocalized(),
            SecondaryButtonText = global ? "" : "Btn_SwitchToOfficialServer".GetLocalized(),
            CloseButtonText = "CancelBtn".GetLocalized()
        };
        var advanced = new Button
        {
            Content = "Btn_ConvertBetweenGlobalAndCN".GetLocalized(),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        bool crossRegion = false;
        advanced.Click += (_, _) => { crossRegion = true; dialog.Hide(); };
        dialog.Content = Stack(10, Text((global ? "Msg_GlobalClientNoSwitchToBili" : "Label_ChooseTargetServer").GetLocalized()), advanced);

        await dialogs.WaitAsync();
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { dialogs.Release(); }
        if (crossRegion) OpenMaintenanceWindow(GameServerScheme.FromPreset(global ? "CN" : "OS"));
        else if (result != ContentDialogResult.None)
            OpenMaintenanceWindow(GameServerScheme.FromPreset(!global && result == ContentDialogResult.Primary ? "Bili" : "CN"));
    }

    private void OpenMaintenanceWindow(GameServerScheme? target)
    {
        if (operation != null) throw new InvalidOperationException("请先结束当前任务");
        maintenanceWindow?.Close();
        string dir = MaintenanceDirectory();
        var child = new Window
        {
            Title = (target == null ? "VerifyGame_Title" : "SwitchServerTitle").GetLocalized(),
            ExtendsContentIntoTitleBar = true,
            SystemBackdrop = new MicaBackdrop()
        };
        SetWindowIcon(child);
        var view = new Views.AdvancedServerSwitchPage { RequestedTheme = Root.RequestedTheme };
        view.Attach(child, this, dir, target);
        child.Content = view;
        var size = AppWindow.Size;
        var pos = AppWindow.Position;
        child.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(pos.X, pos.Y, size.Width, size.Height));
        child.Closed += (_, _) => { if (maintenanceWindow == child) maintenanceWindow = null; };
        maintenanceWindow = child;
        child.Activate();
    }

    internal async Task RunClientMaintenanceAsync(Operation kind, string dir, GameServerScheme target,
        IProgress<GameServerConversionProgress> progress,
        Action<string> status, CancellationTokenSource stop, GameServerDownloadMonitor monitor)
    {
        if (operation != null || starting) throw new InvalidOperationException("请先结束当前任务");
        if (dir != profile.DirectoryPath) throw new InvalidOperationException("游戏目录已更改，请重新打开窗口。");
        startupVersionCheck?.Cancel();
        operation = stop;
        PredownloadButton.IsEnabled = false;
        if (page == 1) Render();
        var queue = DispatcherQueue;
        void Log(string text) => queue.TryEnqueue(() =>
        {
            RecordMaintenance(text);
            if (operation == stop) status(text);
        });
        try
        {
            // The dedicated window already explains the operation and requires a button click.
            var result = await Task.Run(() => maintenance.Value.RunAsync(kind, dir, 0, target, "",
                _ => Task.FromResult(true), progress, Log, stop.Token, monitor));
            GameLaunch.RefreshConvertedPath(profile);
            GameExeManager.CustomPath = profile.GamePath;
            profile.LastTask = $"{DateTime.Now:g} · {result}";
            RecordMaintenance(result);
            Save();
        }
        catch (Exception ex)
        {
            RecordMaintenance(ex is OperationCanceledException ? "AdvancedServerSwitch_Cancelled".GetLocalized() : ex.Message);
            throw;
        }
        finally
        {
            operation = null;
            PredownloadButton.IsEnabled = true;
            if (page is 0 or 1) Render();
            await GuardAsync(() => home.RefreshAsync(profile));
        }
    }

    private void RecordMaintenance(string text)
    {
        if (messages.Count >= 400) messages.RemoveAt(0);
        messages.Add($"{DateTime.Now:T}  {text}");
    }
}
