using System.Runtime.InteropServices;
using GenshinValhalla.Constants;
using WinRT.Interop;
using Microsoft.UI.Xaml.Automation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private FpsKeys? fpsKeys;
    private void ConfigureFps()
    {
        fpsKeys?.Dispose();
        fpsKeys=null;
        if (!profile.QuickFps.Enabled) return;
        profile.QuickFps.Validate();
        fpsKeys=new FpsKeys(WindowNative.GetWindowHandle(this),profile,code=>DispatcherQueue.TryEnqueue(()=>
        {
            _=Guard(()=>
            {
                var item=PluginCatalog.Read(profile).FirstOrDefault(p=>p.Id=="Main" && p.Enabled)
                    ?? throw new InvalidOperationException("请启用主插件");
                var previous=PluginOptions.Read(item).GetValueOrDefault("TargetFps","60");
                ApplyFps(item,profile.QuickFps.Resolve(code,int.Parse(previous)));
            });
        }),code=>ShowNotice($"{VirtualKeyLabel.FromCode(code)} 已被占用，未注册该调帧键",InfoBarSeverity.Error));
    }

    private void ApplyFps(LocalPlugin item,int fps)
    {
        profile.ApplyPluginChanges(item,new Dictionary<string,string> {["FpsUnlock"]="1",["TargetFps"]=fps.ToString()});
        Save();
        ShowNotice($"主插件目标帧率已设为 {fps}",InfoBarSeverity.Success);
    }

    private void FpsPage()
    {
        var f=profile.QuickFps;
        var keys=f.Keys.ToArray();
        int inc=f.Increase,dec=f.Decrease;
        var targets=f.Targets.Select(v=>Field("",v.ToString(),width:120)).ToArray();
        var step=Field("",f.Step.ToString(),width:120);
        var rows=new List<UIElement>();
        Card("快捷调帧",
            SwitchRow("启用调帧热键","修改主插件的目标帧率。按键在启动器运行期间生效。",f.Enabled,v=>{ f.Enabled=v; ConfigureFps(); },"\uF4B8"),
            SwitchRow("仅游戏在前台时启用","切出游戏时释放按键。",f.GameOnly,v=>{ f.GameOnly=v; ConfigureFps(); },"\uE7FC"));
        for(int i=0;i<5;i++)
        {
            var n=i;
            var key=KeyPicker(keys[i],v=>keys[n]=v);
            AutomationProperties.SetName(key,$"档位 {i+1} 快捷键");
            AutomationProperties.SetName(targets[i],$"档位 {i+1} 帧率");
            rows.Add(Setting($"档位 {i+1}",Line(10,targets[i],Text("FPS"),key),glyph:"\uE713"));
        }
        rows.Add(Setting("调整步长",step,"每次增减的帧率。","\uE945"));
        rows.Add(Setting("增加帧率",KeyPicker(inc,v=>inc=v),glyph:"\uF4B8"));
        rows.Add(Setting("降低帧率",KeyPicker(dec,v=>dec=v),glyph:"\uF4B8"));
        rows.Add(Setting("保存档位与按键",Click("保存",()=>
        {
            var draft=new FpsPreferences { Enabled=f.Enabled,GameOnly=f.GameOnly,Keys=keys.ToArray(),Increase=inc,Decrease=dec,
                Step=int.Parse(step.Text), Targets=targets.Select(box=>int.Parse(box.Text)).ToArray() };
            draft.Validate();
            profile.QuickFps=draft;
            Save();
            ShowNotice("已保存调帧设置",InfoBarSeverity.Success);
            ConfigureFps();
            Render();
        }),"点击按键框后按下新键，退格键清除绑定。","\uF4B8"));
        Card("帧率档位",rows.ToArray());
    }
}

// Register only the chosen keys. The foreground event releases them while other apps are active.
internal sealed class FpsKeys : IDisposable
{
    private delegate nint WindowProc(nint hwnd,uint message,nuint w,nint l,nuint id,nuint data);
    private delegate void EventProc(nint hook,uint evt,nint hwnd,int obj,int child,uint thread,uint time);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd,WindowProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd,WindowProc proc,nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd,uint message,nuint w,nint l);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min,uint max,nint dll,EventProc callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint handle);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);

    private readonly nint window,hook;
    private readonly WindowProc proc;
    private readonly EventProc foreground;
    private readonly HashSet<int> registered=[];
    private bool disposed;
    private const int Base=0x6A00;
    public FpsKeys(nint hwnd,LocalProfile profile,Action<int> pressed,Action<int> conflict)
    {
        window=hwnd;
        bool GameActive()
        {
            if (!profile.QuickFps.GameOnly) return true;
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
                using var process=Process.GetProcessById((int)pid);
                var image=process.ProcessName+".exe";
                return image.Equals(GameConstants.CN_EXE,StringComparison.OrdinalIgnoreCase) ||
                    image.Equals(GameConstants.OS_EXE,StringComparison.OrdinalIgnoreCase) ||
                    image.Equals(Path.GetFileName(profile.GamePath),StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        void Sync()
        {
            if (disposed) return;
            if (!GameActive()) { ReleaseKeys(); return; }
            foreach (var key in profile.QuickFps.Bindings)
            {
                if (registered.Contains(key)) continue;
                if (RegisterHotKey(window,Base+key,0x4000,(uint)key)) registered.Add(key);
                else conflict(key);
            }
        }
        proc=(h,msg,w,l,id,data)=>
        {
            var key=(int)w-Base;
            if (msg!=0x312 || !registered.Contains(key)) return DefSubclassProc(h,msg,w,l);
            if (!disposed && GameActive()) pressed(key);
            return 0;
        };
        foreground=(_,_,_,_,_,_,_)=>Sync();
        if (!SetWindowSubclass(window,proc,Base,0)) throw new IOException("无法初始化调帧热键");
        if (profile.QuickFps.GameOnly)
        {
            hook=SetWinEventHook(3,3,0,foreground,0,0,0);
            if (hook==0) { Dispose(); throw new IOException("无法监听前台窗口变化"); }
        }
        Sync();
    }
    private void ReleaseKeys()
    {
        foreach (var key in registered) UnregisterHotKey(window,Base+key);
        registered.Clear();
    }
    public void Dispose()
    {
        disposed=true;
        if (hook!=0) UnhookWinEvent(hook);
        ReleaseKeys();
        RemoveWindowSubclass(window,proc,Base);
    }
}
