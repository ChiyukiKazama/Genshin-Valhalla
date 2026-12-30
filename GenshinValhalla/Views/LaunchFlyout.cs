using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private Flyout? launchFlyout;
    private event Action? LaunchOptionsChanged;

    private async void LaunchParametersClicked(object sender,RoutedEventArgs e) =>
        await Guard(()=>ToggleLaunchFlyout((FrameworkElement)sender));

    private void ToggleLaunchFlyout(FrameworkElement anchor)
    {
        if (launchFlyout is { } current)
        {
            current.Hide();
            return;
        }

        var bounds=anchor.TransformToVisual(Root).TransformBounds(new Rect(0,0,anchor.ActualWidth,anchor.ActualHeight));
        double above=bounds.Top-52,below=Root.ActualHeight-bounds.Bottom-14;
        bool up=anchor==LaunchParametersButton ? above>=320 || above>below : below<320 && above>below;
        var popup=new Flyout
        {
            FlyoutPresenterStyle=StyleFor("LaunchFlyoutStyle"),
            Placement=up ? FlyoutPlacementMode.Top : FlyoutPlacementMode.Bottom
        };
        var rows=Stack(0);
        rows.Padding=new Thickness(18,0,18,10);
        foreach (var item in LaunchOptionRows(popup))
        {
            if (rows.Children.Count>0)
                rows.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
                    { Style=StyleFor("RowDividerStyle"),Margin=new Thickness(0,2,0,2) });
            if (item is Grid row)
            {
                row.Margin=new Thickness(0);
                row.Padding=new Thickness(0,6,0,6);
                row.MinHeight=40;
            }
            rows.Children.Add(item);
        }
        var header=Line(10,LaunchParametersIcon(17),Strong(LocalText.Label("启动参数"),15));
        header.Margin=new Thickness(18,14,18,8);
        var scroll=new ScrollViewer
        {
            Content=rows,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            HorizontalScrollMode=ScrollMode.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=Math.Clamp((up ? above : below)-48,150,516)
        };
        var panel=Stack(0,header,scroll);
        panel.Width=Math.Min(500,Root.ActualWidth-32);
        panel.RequestedTheme=Root.RequestedTheme;
        popup.Content=panel;
        void Dismiss(object sender,RoutedEventArgs e) => popup.Hide();
        popup.Closed+=(_,_)=>
        {
            anchor.Unloaded-=Dismiss;
            launchFlyout=null;
        };
        popup.ShowAt(anchor);
        anchor.Unloaded+=Dismiss;
        launchFlyout=popup;
    }

    // SettingsPage reorders its sections. A delayed Unloaded can arrive after a control was reattached.
    private static void WhileLoaded(FrameworkElement control,Action attach,Action detach)
    {
        bool attached=false;
        void Sync(object sender,RoutedEventArgs e)
        {
            if (attached==control.IsLoaded) return;
            attached=control.IsLoaded;
            if (attached) attach();
            else detach();
        }
        control.Loaded+=Sync;
        control.Unloaded+=Sync;
    }

    // Only refresh the changed field so edits elsewhere don't discard an unfinished resolution.
    private void WatchLaunchOption<T>(FrameworkElement control,Func<T> read,Action<T> update)
    {
        var value=read();
        void Refresh()
        {
            var current=read();
            if (EqualityComparer<T>.Default.Equals(current,value)) return;
            value=current;
            update(current);
        }
        WhileLoaded(control,()=> { LaunchOptionsChanged+=Refresh; Refresh(); },()=>LaunchOptionsChanged-=Refresh);
    }

    private void SaveLaunchOptions()
    {
        Save();
        LaunchOptionsChanged?.Invoke();
    }

    private ComboBox LaunchChoice(string[] labels,Func<int> read,Action<int> write)
    {
        var box=new ComboBox { ItemsSource=labels.Select(LocalText.Label).ToArray(),
            SelectedIndex=Math.Clamp(read(),0,labels.Length-1) };
        WatchLaunchOption(box,read,i=>box.SelectedIndex=i);
        box.SelectionChanged+=(_,_)=>
        {
            if (box.SelectedIndex<0 || box.SelectedIndex==read()) return;
            write(box.SelectedIndex);
            SaveLaunchOptions();
        };
        return box;
    }

    private ToggleSwitch LaunchToggle(Func<bool> read,Action<bool> write)
    {
        var toggle=new ToggleSwitch { IsOn=read(),OnContent="",OffContent="",MinWidth=0,Width=48 };
        WatchLaunchOption(toggle,read,on=>toggle.IsOn=on);
        toggle.Toggled+=(_,_)=>
        {
            if (toggle.IsOn==read()) return;
            write(toggle.IsOn);
            SaveLaunchOptions();
        };
        return toggle;
    }
}
