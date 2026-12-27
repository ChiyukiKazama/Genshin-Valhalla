using System.Runtime.InteropServices;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    [DllImport("winmm.dll",CharSet=CharSet.Unicode,EntryPoint="PlaySoundW",ExactSpelling=true)]
    private static extern bool PlaySound(string file,nint module,uint flags);

    private void PlayLaunchSound()
    {
        if (profile.Sound && (!File.Exists(profile.SoundPath) || !PlaySound(profile.SoundPath,0,0x20003))) MessageBeep(0x40);
    }

    private void ApplyPriority()
    {
        using var process=Process.GetCurrentProcess();
        process.PriorityClass=profile.Priority switch
        {
            1=>ProcessPriorityClass.BelowNormal,2=>ProcessPriorityClass.AboveNormal,_=>ProcessPriorityClass.Normal
        };
    }

    private void ResumeGames()
    {
        foreach (var row in profile.ActiveGames.ToArray())
        {
            Process? game=null;
            try
            {
                game=Process.GetProcessById(row.Pid);
                if ((DateTimeOffset)game.StartTime==row.Started)
                {
                    TrackGame(game,row);
                    continue;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            game?.Dispose();
            profile.ActiveGames.Remove(row);
        }
        Save();
    }

    private void CheckpointGames()
    {
        var now=DateTimeOffset.Now;
        for (int i=0;i<profile.ActiveGames.Count;i++)
        {
            var row=profile.ActiveGames[i];
            profile.AddPlayTime(row.From,now);
            profile.ActiveGames[i]=row with { From=now };
        }
    }

    private void TrackGame(Process game,PlaySession? existing=null)
    {
        var row=existing ?? new PlaySession(game.Id,game.StartTime,game.StartTime);
        if (existing==null)
        {
            profile.ActiveGames.Add(row);
            Save();
        }
        _=GuardAsync(async ()=>
        {
            using (game)
            {
                await game.WaitForExitAsync();
                if (!profile.ActiveGames.Remove(row)) return;
                profile.AddPlayTime(row.From,game.ExitTime);
                Save();
            }
            await home.RefreshAsync(profile);
            if (home.IsGameRunning && !IsExiting) UpdateLaunchButtons();
            if (page==3 && sections[3]==3) Render();
        });
    }

    private void TimePage()
    {
        var total=TimeSpan.FromSeconds(profile.PlaySeconds);
        Card("游戏时长",Text($"累计 {total.TotalHours:F1} 小时 · 正在记录 {profile.ActiveGames.Count} 个会话"),
            Muted("游戏退出时按自然日记入。关闭启动器时保存进度，重新打开时继续跟踪仍在运行的游戏。"));
        var rows=profile.DailySeconds.OrderByDescending(x=>x.Key).Select(pair=>
            $"{pair.Key}     {TimeSpan.FromSeconds(pair.Value).TotalHours:F2} 小时").ToList();
        if (rows.Count>0) Card("每日时长",new ListView {ItemsSource=rows,MaxHeight=365});
    }
}
