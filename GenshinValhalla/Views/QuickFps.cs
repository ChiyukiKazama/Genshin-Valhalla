using System.Runtime.InteropServices;
using GenshinValhalla.Constants;
using WinRT.Interop;
using Microsoft.UI.Xaml.Automation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private FpsKeys? fpsKeys;
    private readonly HashSet<int> failedFpsKeys=[];
    private event Action? FpsRegistrationChanged;

    private void FpsRegistration(int code,bool registered)
    {
        bool changed=registered ? failedFpsKeys.Remove(code) : failedFpsKeys.Add(code);
        if (!changed) return;
        if (!registered)
            ShowNotice($"{VirtualKeyLabel.FromCode(code)} 注册失败，调帧热键未生效。请检查按键是否被占用。",InfoBarSeverity.Error);
        FpsRegistrationChanged?.Invoke();
    }

    private void ConfigureFps()
    {
        fpsKeys?.Dispose();
        fpsKeys=null;
        var fps=profile.QuickFps;
        if (failedFpsKeys.RemoveWhere(key=>!fps.Enabled || !fps.Bindings.Contains(key))!=0)
            FpsRegistrationChanged?.Invoke();
        if (!fps.Enabled) return;
        fps.Validate();
        fpsKeys=new FpsKeys(WindowNative.GetWindowHandle(this),profile,code=>DispatcherQueue.TryEnqueue(()=>
        {
            _=Guard(()=>
            {
                var item=PluginCatalog.Read(profile).FirstOrDefault(p=>p.Id=="Main" && p.Enabled)
                    ?? throw new InvalidOperationException("请启用主插件");
                var previous=PluginOptions.Read(item).GetValueOrDefault("TargetFps","60");
                ApplyFps(item,fps.Resolve(code,int.Parse(previous)));
            });
        }),FpsRegistration);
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
        TextBox Number(string title,Func<int> read,Action<int> set,int max)
        {
            var box=Field("",read().ToString(),width:120);
            AutomationProperties.SetName(box,title);
            void Commit()
            {
                if (!int.TryParse(box.Text,out int value) || value<1 || value>max)
                {
                    box.Text=read().ToString();
                    ShowNotice($"{title} 应在 1 到 {max} 之间，已保留原值",InfoBarSeverity.Error);
                    return;
                }
                if (value==read()) return;
                set(value);
                Save();
            }
            box.LostFocus+=(_,_)=>Commit();
            box.KeyDown+=(_,args)=>
            {
                if (args.Key!=Windows.System.VirtualKey.Enter) return;
                args.Handled=true;
                Commit();
            };
            return box;
        }
        FrameworkElement Binding(string title,Func<int> read,Action<int> set)
        {
            var key=KeyPicker(read(),_=>{},code=>
            {
                int previous=read();
                if (code==previous) return true;
                set(code);
                try
                {
                    f.Validate();
                    ConfigureFps();
                    if (failedFpsKeys.Contains(code))
                    {
                        set(previous);
                        ConfigureFps();
                        return false;
                    }
                    Save();
                    return true;
                }
                catch (Exception ex)
                {
                    set(previous);
                    ShowNotice(ex.Message,InfoBarSeverity.Error);
                    if (fpsKeys==null && f.Enabled) _=Guard(ConfigureFps);
                    return false;
                }
            });
            AutomationProperties.SetName(key,title);
            // Game-only bindings may fail long after leaving Settings. Keep the last result
            // visible until Windows accepts the key or the user changes it.
            var warning=new TextBlock { Style=StyleFor("CriticalRowCaptionStyle"),Text="未生效",
                VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed };
            void Refresh()
            {
                bool failed=failedFpsKeys.Contains(read());
                warning.Visibility=Show(failed);
                AutomationProperties.SetHelpText(key,failed ? "注册失败，请更换快捷键" : "");
            }
            WhileLoaded(key,()=> { FpsRegistrationChanged+=Refresh; Refresh(); },()=>FpsRegistrationChanged-=Refresh);
            return Line(8,warning,key);
        }
        var rows=new List<UIElement>();
        Card("快捷调帧",
            SwitchRow("启用调帧热键","修改主插件的目标帧率。按键在启动器运行期间生效。",f.Enabled,v=>{ f.Enabled=v; ConfigureFps(); },"\uF4B8"),
            SwitchRow("仅游戏在前台时启用","切出游戏时释放按键。",f.GameOnly,v=>{ f.GameOnly=v; ConfigureFps(); },"\uE7FC"));
        for(int i=0;i<5;i++)
        {
            var n=i;
            var key=Binding($"档位 {i+1} 快捷键",()=>f.Keys[n],v=>f.Keys[n]=v);
            var target=Number($"档位 {i+1} 帧率",()=>f.Targets[n],v=>f.Targets[n]=v,100000);
            rows.Add(Setting($"档位 {i+1}",Line(10,target,Text("FPS"),key),glyph:"\uE713"));
        }
        rows.Add(Setting("调整步长",Number("调整步长",()=>f.Step,v=>f.Step=v,1000),"每次增减的帧率。","\uE945"));
        rows.Add(Setting("增加帧率",Binding("增加帧率",()=>f.Increase,v=>f.Increase=v),glyph:"\uF4B8"));
        rows.Add(Setting("降低帧率",Binding("降低帧率",()=>f.Decrease,v=>f.Decrease=v),
            "按键即改即存，退格键清除。数值按回车或移开焦点保存。","\uF4B8"));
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
    public FpsKeys(nint hwnd,LocalProfile profile,Action<int> pressed,Action<int,bool> registration)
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
                bool success=RegisterHotKey(window,Base+key,0x4000,(uint)key);
                if (success) registered.Add(key);
                registration(key,success);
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
