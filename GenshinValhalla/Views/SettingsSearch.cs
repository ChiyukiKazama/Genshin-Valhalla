/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace GenshinValhalla;

public sealed partial class MainWindow
{
    private sealed record SearchRow(string Title, string Section, Grid Element)
    {
        public string Caption => $"{LocalText.Label(Title)}  ·  {LocalText.Label(Section)}";
    }

    private readonly List<SearchRow> searchRows = [];
    private Grid? highlightedRow;
    private Brush? originalBackground;
    private DispatcherTimer? highlightTimer;

    // Card already receives the rows. Index those controls once, before WinUI expands their templates.
    private void IndexSettings(string section, UIElement item)
    {
        if (item is Grid { Tag: string title } row)
            searchRows.Add(new SearchRow(title, section, row));
        else if (item is StackPanel container)
            foreach (var child in container.Children) IndexSettings(section, child);
    }

    private IEnumerable<SearchRow> FindSettings(string query)
    {
        bool Match(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        return searchRows.Where(row => row.Element.Visibility == Visibility.Visible &&
                (Match(row.Title) || Match(row.Section) || Match(row.Caption) ||
                 row.Title=="主题强调色" && Match("启动按钮颜色") ||
                 row.Title=="签到项目" && (Match("游戏签到") || Match("社区签到") ||
                    Match(LocalText.Label("游戏签到")) || Match(LocalText.Label("社区签到"))) ||
                 row.Title=="启动方式" && (Match("插件启动") || Match("注入启动") || Match("普通启动") ||
                    Match(LocalText.Label("注入启动")) || Match(LocalText.Label("普通启动")))))
            .OrderByDescending(row => Match(row.Title) || Match(LocalText.Label(row.Title)));
    }

    private AutoSuggestBox SettingsSearch()
    {
        // Read the catalog only when a search starts, once per visit to Settings.
        Dictionary<string,LocalPlugin>? plugins = null;
        IEnumerable<string> FindPlugins(string query)
        {
            if (plugins == null)
            {
                plugins = [];
                try
                {
                    foreach (var item in PluginCatalog.Read(profile))
                        if (!item.Id.Equals("Main",StringComparison.OrdinalIgnoreCase))
                            plugins[$"{DisplayPlugin(item)}  ·  插件设置 · {item.Id}"] = item;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    DebugLog.Info(nameof(MainWindow), $"Plugin search unavailable: {ex.Message}");
                }
            }
            return plugins.Where(p => p.Key.Contains(query,StringComparison.OrdinalIgnoreCase)
                || p.Value.Name.Contains(query,StringComparison.OrdinalIgnoreCase)).Select(p => p.Key);
        }

        var search = new AutoSuggestBox
        {
            PlaceholderText = "SettingsSearchPlaceholder".GetLocalized(), QueryIcon = Icon("\uE721",14),
            Width = 320, Height = 36, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center
        };
        search.Text=pageSearch;
        search.TextChanged += (_,args) =>
        {
            if (args.Reason==AutoSuggestionBoxTextChangeReason.SuggestionChosen) return;
            pageSearch=search.Text;
            if (args.Reason!=AutoSuggestionBoxTextChangeReason.UserInput) return;
            var query = search.Text.Trim();
            search.ItemsSource = query.Length == 0 ? null : FindSettings(query).Select(row => row.Caption)
                .Concat(SettingLinks.Keys.Where(key => key.Contains(query,StringComparison.OrdinalIgnoreCase)))
                .Concat(FindPlugins(query))
                .Take(12).ToArray();
        };
        search.QuerySubmitted += async (_,args) =>
        {
            var chosen = args.ChosenSuggestion as string;
            var query = args.QueryText.Trim();
            if (query.Length == 0 && chosen == null) return;
            var row = chosen == null ? FindSettings(query).FirstOrDefault() : searchRows.FirstOrDefault(r => r.Caption == chosen);
            if (row != null)
            {
                RevealSetting(row);
                return;
            }
            var link = SettingLinks.FirstOrDefault(p => chosen == null
                ? p.Key.Contains(query,StringComparison.OrdinalIgnoreCase) : p.Key == chosen);
            if (link.Key != null)
            {
                if (link.Value.Page==5) await GuardAsync(()=>EditConfig(MainPlugin()));
                else Navigate(link.Value.Page,link.Value.Tab);
                return;
            }
            var caption = chosen ?? FindPlugins(query).FirstOrDefault();
            if (caption != null && plugins != null && plugins.TryGetValue(caption,out var plugin))
                await GuardAsync(()=>EditConfig(plugin));
            else ShowNotice("没有找到匹配的设置");
        };
        return search;
    }

    private void RevealSetting(SearchRow result)
    {
        ClearHighlight();
        // A section jump and an animated bring-into-view can finish in the opposite order.
        RevealSection(result.Section == "帧率档位" ? "快捷调帧" : result.Section, result.Element);
        highlightedRow = result.Element;
        originalBackground = highlightedRow.Background;
        var color = Root.ActualTheme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0x24, 0, 0, 0)
            : Windows.UI.Color.FromArgb(0x30, 255, 255, 255);
        highlightedRow.Background = new SolidColorBrush(color);
        highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        highlightTimer.Tick += (_,_) => ClearHighlight();
        highlightTimer.Start();
    }

    private void ClearHighlight()
    {
        highlightTimer?.Stop();
        highlightTimer = null;
        if (highlightedRow != null) highlightedRow.Background = originalBackground;
        highlightedRow = null;
        originalBackground = null;
    }
}
