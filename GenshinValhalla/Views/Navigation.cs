using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Windows.System;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    // Session-only. A history entry owns its own snapshot, even on a later visit to the same page.
    private readonly record struct Destination(int Page,int Tab,string? Plugin);
    private sealed record ViewState(Destination Target,double Offset=0,string Search="",string Group="全部",
        string? Archive=null,double PresetOffset=0,double ListOffset=0);
    private readonly Dictionary<Destination,ViewState> lastViews=[];
    private readonly List<ViewState> past=[], future=[];
    private string pageSearch="";
    private string? wishArchive;
    private ScrollViewer? presetStrip,innerList;
    private ListView? wishRows;
    private Destination CurrentTarget => new(page,page==4 ? 0 : sections[page],page==5 ? configId : null);

    private ViewState Remember()
    {
        var state=new ViewState(CurrentTarget,(page==0 ? Scene : Scroll).VerticalOffset,pageSearch,
            page==5 ? configFilter : "全部",wishArchive,
            page==0 ? PresetsScroll.VerticalOffset : presetStrip?.HorizontalOffset ?? 0,
            innerList?.VerticalOffset ?? 0);
        lastViews[state.Target]=state;
        return state;
    }

    private static void Push(List<ViewState> stack,ViewState state)
    {
        if (stack.Count==64) stack.RemoveAt(0);
        stack.Add(state);
    }

    private void Navigate(int target,int? tab=null,bool immediate=false,string? plugin=null)
    {
        if (target==1 && tab==2) { target=6; tab=0; }
        if (target==1 && tab==1) { target=4; tab=4; }
        if (target==2 && tab==2) { target=4; tab=5; }
        var destination=new Destination(target,target==4 ? 0 : tab ?? 0,target==5 ? plugin ?? configId : null);
        ChangePage(target,immediate,()=>
        {
            var current=Remember();
            var jump=target==4 ? tab : null;
            if (current.Target!=destination || jump!=null)
            {
                Push(past,current);
                future.Clear();
            }
            var next=lastViews.GetValueOrDefault(destination) ?? new ViewState(destination);
            ShowView(next,jump);
        });
    }

    private void ShowView(ViewState state,int? jump=null)
    {
        page=state.Target.Page;
        sections[page]=jump ?? state.Target.Tab;
        if (state.Target.Plugin!=null) configId=state.Target.Plugin;
        RenderPage(state,jump!=null);
        if (page is 0 or 1) _=GuardAsync(()=>home.RefreshAsync(profile));
        if (page==5) _=GuardAsync(()=>home.RefreshGameStatusAsync(profile));
    }

    private bool Travel(bool forward)
    {
        var source=forward ? future : past;
        if (IsExiting || dialogs.CurrentCount==0 || !Root.IsLoaded ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(p=>p.IsLightDismissEnabled)) return false;
        if (pendingPage!=null)
        {
            ChangePage(page,true,()=>{});
            return true;
        }
        if (source.Count==0) return false;
        var next=source[^1];
        source.RemoveAt(source.Count-1);
        Push(forward ? past : future,Remember());
        ChangePage(next.Target.Page,true,()=>ShowView(next));
        return true;
    }

    private void BackTo(string title,int target,int tab)
    {
        if (past.Count>0) title="返回"+LocalText.Label(PageTitles[past[^1].Target.Page]);
        var back=SymbolButton(title,"\uE72B",()=>Guard(()=> { if (!Travel(false)) Navigate(target,tab); }));
        back.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
        Tabs.Children.Add(back);
    }

    private void RestorePosition(ViewState state,bool jump)
    {
        var viewer=page==0 ? Scene : Scroll;
        viewer.UpdateLayout();
        if (jump) RevealSection(SettingsSection(sections[4]));
        else
        {
            viewer.ChangeView(null,Math.Min(viewer.ScrollableHeight,state.Offset),null,true);
            if (page==4) SyncSection();
        }
        if (page==0) PresetsScroll.ChangeView(null,state.PresetOffset,null,true);
        else presetStrip?.ChangeView(state.PresetOffset,null,null,true);
        if (wishRows!=null) innerList=FindScrollViewer(wishRows);
        innerList?.ChangeView(null,state.ListOffset,null,true);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root,i)) is { } found) return found;
        return null;
    }

    // A driver can send both a browser key and WM_APPCOMMAND for a single press.
    private long lastBrowserInput;
    private bool lastForward,lastCommand;
    private bool BrowserInput(bool forward,bool command=false)
    {
        var now=Environment.TickCount64;
        if (forward==lastForward && command!=lastCommand && now-lastBrowserInput<120) return true;
        lastForward=forward;
        lastCommand=command;
        lastBrowserInput=now;
        return Travel(forward);
    }

    private void ConfigureNavigationInput()
    {
        Root.KeyDown+=(_,args)=>
        {
            if (args.Handled || args.Key is not (VirtualKey.Escape or VirtualKey.GoBack or VirtualKey.GoForward)) return;
            if (args.KeyStatus.WasKeyDown) { args.Handled=true; return; }
            args.Handled=args.Key==VirtualKey.Escape ? Travel(false) : BrowserInput(args.Key==VirtualKey.GoForward);
        };
        foreach (var key in new[]{VirtualKey.Left,VirtualKey.Right})
        {
            var shortcut=new KeyboardAccelerator { Key=key,Modifiers=VirtualKeyModifiers.Menu };
            shortcut.Invoked+=(_,args)=>args.Handled=Travel(key==VirtualKey.Right);
            Root.KeyboardAccelerators.Add(shortcut);
        }

        var hwnd=WindowNative.GetWindowHandle(this);
        navigationProc=NavigationMessage;
        void Observe(nint window)
        {
            if (window!=0 && SetWindowSubclass(window,navigationProc,1,0))
                Closed+=(_,_)=>RemoveWindowSubclass(window,navigationProc,1);
        }
        Observe(hwnd);
        Root.Loaded+=(_,_)=>Observe(FindWindowExW(hwnd,0,"Microsoft.UI.Content.DesktopChildSiteBridge",null));
    }

    private delegate nint NavigationProc(nint hwnd,uint message,nuint w,nint l,nuint id,nuint data);
    private NavigationProc? navigationProc;
    private int sideButtonDispatch;
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint FindWindowExW(nint parent,nint after,string className,string? title);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd,NavigationProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd,NavigationProc proc,nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd,uint message,nuint w,nint l);

    private nint NavigationMessage(nint hwnd,uint message,nuint w,nint l,nuint id,nuint data)
    {
        const uint WM_XBUTTONUP=0x020C, WM_NCXBUTTONUP=0x00AC, WM_APPCOMMAND=0x0319;
        // DefWindowProc synthesizes a nested browser command for an unhandled side button.
        // Keep normal pointer processing, but only navigate on independently sent commands.
        if (message is WM_XBUTTONUP or WM_NCXBUTTONUP)
        {
            sideButtonDispatch++;
            try { return DefSubclassProc(hwnd,message,w,l); }
            finally { sideButtonDispatch--; }
        }
        if (message==WM_APPCOMMAND && ((l>>16)&0xfff) is 1 or 2)
        {
            if (sideButtonDispatch!=0 && (l&0x80000000L)!=0) return 1;
            bool forward=((l>>16)&0xfff)==2;
            DispatcherQueue.TryEnqueue(()=>BrowserInput(forward,command:true));
            return 1;
        }
        return DefSubclassProc(hwnd,message,w,l);
    }
}
