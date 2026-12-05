using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ArcGIS.Desktop.Framework;
using Microsoft.Win32;

namespace GISAgent.Pro;

public partial class ChatView : UserControl
{
    private ChatPane? pane;
    private ApplicationTheme? appliedTheme;
    private bool completingReference;

    public ChatView() => InitializeComponent();

    private void ViewLoaded(object sender, RoutedEventArgs args)
    {
        ApplyTheme();
        IsVisibleChanged += VisibilityChanged;
        SystemParameters.StaticPropertyChanged += SystemThemeChanged;
        BindPane(DataContext as ChatPane);
        UpdateState();
    }

    private void ViewUnloaded(object sender, RoutedEventArgs args)
    {
        IsVisibleChanged -= VisibilityChanged;
        SystemParameters.StaticPropertyChanged -= SystemThemeChanged;
        BindPane(null);
    }

    private void ViewDataContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!IsLoaded) return;
        BindPane(args.NewValue as ChatPane);
        UpdateState();
    }

    private void BindPane(ChatPane? target)
    {
        if (pane != null) pane.PropertyChanged -= PaneChanged;
        pane = target;
        if (pane != null) pane.PropertyChanged += PaneChanged;
    }

    private void PaneChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ChatPane.Started) or nameof(ChatPane.Busy) or nameof(ChatPane.CanStop))
            UpdateState();
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (IsVisible) ApplyTheme();
    }

    private void SystemThemeChanged(object? sender, PropertyChangedEventArgs args) =>
        _ = Dispatcher.BeginInvoke(() => ApplyTheme(force: true));

    private void ApplyTheme(bool force = false)
    {
        var theme = FrameworkApplication.ApplicationTheme;
        if (!force && appliedTheme == theme) return;
        appliedTheme = theme;
        if (theme == ApplicationTheme.HighContrast || SystemParameters.HighContrast)
        {
            Resources["AgentSurface"] = SystemColors.WindowBrush;
            Resources["AgentText"] = SystemColors.WindowTextBrush;
            Resources["AgentMuted"] = SystemColors.WindowTextBrush;
            Resources["AgentBorder"] = SystemColors.WindowTextBrush;
            Resources["AgentSubtle"] = SystemColors.ControlBrush;
            Resources["AgentAction"] = SystemColors.HighlightBrush;
            Resources["AgentActionText"] = SystemColors.HighlightTextBrush;
            return;
        }
        var dark = theme == ApplicationTheme.Dark;
        SetBrush("AgentSurface", dark ? "#282828" : "#FFFFFF");
        SetBrush("AgentText", dark ? "#F1F1F1" : "#212121");
        SetBrush("AgentMuted", dark ? "#BEBEBE" : "#5D6268");
        SetBrush("AgentBorder", dark ? "#555555" : "#D9DCE0");
        SetBrush("AgentSubtle", dark ? "#363636" : "#F4F6F8");
        SetBrush("AgentAction", dark ? "#D4E7FC" : "#25384D");
        SetBrush("AgentActionText", dark ? "#172737" : "#FFFFFF");
    }

    private void SetBrush(string name, string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        Resources[name] = brush;
    }

    private void UpdateState()
    {
        if (pane == null) return;
        ApplyTheme();
        var started = pane.Started;
        var target = started ? BottomInput : StartInput;
        if (!ReferenceEquals(target.Content, Composer))
        {
            RootGrid.Children.Remove(Composer);
            StartInput.Content = null;
            BottomInput.Content = null;
            target.Content = Composer;
            Composer.Visibility = Visibility.Visible;
        }
        StartScroll.Visibility = started ? Visibility.Collapsed : Visibility.Visible;
        HistoryScroll.Visibility = started ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = !pane.Busy && !string.IsNullOrWhiteSpace(PromptBox.Text);
        SendButton.Visibility = pane.CanStop ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = pane.CanStop ? Visibility.Visible : Visibility.Collapsed;
        NewButton.IsEnabled = !pane.Busy;
        SettingsButton.IsEnabled = !pane.Busy;
        ModelButton.IsEnabled = !pane.Busy;
        RootButton.IsEnabled = !pane.Busy;
        DatabaseButton.IsEnabled = !pane.Busy;
        AttachmentButton.IsEnabled = !pane.Busy;
        ContextButton.IsEnabled = !pane.Busy;
    }

    private void HistoryChanged(object sender, ScrollChangedEventArgs args)
    {
        if (args.ExtentHeightChange > 0 &&
            args.VerticalOffset + args.ViewportHeight >= args.ExtentHeight - args.ExtentHeightChange - 24)
            HistoryScroll.ScrollToEnd();
    }

    private void PromptChanged(object sender, TextChangedEventArgs args)
    {
        if (Placeholder == null || SendButton == null) return;
        Placeholder.Visibility = PromptBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = pane?.Busy != true && !string.IsNullOrWhiteSpace(PromptBox.Text);
        if (!completingReference && pane?.Busy == false && PromptBox.IsKeyboardFocused &&
            args.Changes.Any(change => change.AddedLength == 1 && change.Offset == PromptBox.Text.Length - 1) &&
            PromptBox.Text.EndsWith('@'))
            _ = BuildContextMenuAsync(PromptBox, insertReference: true);
    }

    private async void PromptKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
        args.Handled = true;
        await SubmitAsync();
    }

    private async void SendPrompt(object sender, RoutedEventArgs args) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (pane == null || pane.Busy) return;
        var text = PromptBox.Text;
        if (await pane.SendAsync(text) && PromptBox.Text == text)
        {
            PromptBox.Clear();
            HistoryScroll.ScrollToEnd();
        }
        PromptBox.Focus();
    }

    private async void StopPrompt(object sender, RoutedEventArgs args)
    {
        if (pane != null) await pane.StopAsync();
    }

    private async void NewTask(object sender, RoutedEventArgs args)
    {
        if (pane == null) return;
        await pane.NewSessionAsync();
        if (!pane.Started) PromptBox.Clear();
        PromptBox.Focus();
    }

    private void UseExample(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string text } && pane?.Busy == false)
        {
            PromptBox.Text = text;
            PromptBox.CaretIndex = text.Length;
            PromptBox.Focus();
        }
    }

    private void AttachData(object sender, RoutedEventArgs args)
    {
        if (pane?.Busy != false) return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = "选择要引用的数据或结果文件" };
        if (dialog.ShowDialog() == true) pane.AddAttachments(dialog.FileNames);
    }

    private void RemoveAttachment(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string path } && pane?.Busy == false) pane.Attachments.Remove(path);
    }

    private async void ShowContext(object sender, RoutedEventArgs args) =>
        await BuildContextMenuAsync(ContextButton, insertReference: false);

    private async Task BuildContextMenuAsync(FrameworkElement anchor, bool insertReference)
    {
        if (pane?.Busy != false) return;
        try
        {
            var overview = await pane.RefreshContextLabelsAsync();
            if (pane.Busy || Settings.Visibility == Visibility.Visible ||
                (insertReference && (!PromptBox.IsKeyboardFocused || !PromptBox.Text.EndsWith('@')))) return;
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxWidth = 335 };
            var caption = overview.projectName.Length == 0 ? "尚未打开工程" : overview.projectName;
            menu.Items.Add(new MenuItem { Header = caption, IsEnabled = false });
            foreach (var layer in overview.maps.FirstOrDefault(map => map.id == overview.activeMap)?.layers.Take(24) ?? [])
                if (!layer.broken) AddReference(menu, layer.name, layer.source, layer.id);
            foreach (var path in overview.attachments.Concat(overview.geodatabases).Take(16))
                AddReference(menu, Path.GetFileName(path), path, "");
            if (overview.researchRoot.Length > 0) AddReference(menu, "科研目录", overview.researchRoot, "");
            if (menu.Items.Count == 1) menu.Items.Add(new MenuItem { Header = "当前可引用内容为空", IsEnabled = false });
            menu.IsOpen = true;
        }
        catch (Exception) { /* The dockpane displays the context error. */ }
    }

    private void AddReference(ContextMenu list, string title, string path, string layerId)
    {
        var item = new MenuItem
        {
            Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 },
            ToolTip = path.Length == 0 ? layerId : path
        };
        item.Click += (_, _) =>
        {
            completingReference = true;
            try
            {
                var text = path.Length == 0 ? title + " [" + layerId + "]" : title + " [" + path + "]";
                var offset = PromptBox.CaretIndex;
                var prefix = offset > 0 && PromptBox.Text[offset - 1] == '@' ? "" : "@";
                PromptBox.Text = PromptBox.Text.Insert(offset, prefix + text + " ");
                PromptBox.CaretIndex = offset + prefix.Length + text.Length + 1;
                PromptBox.Focus();
            }
            finally { completingReference = false; }
        };
        list.Items.Add(item);
    }

    private async void OpenSettings(object sender, RoutedEventArgs args) => await ViewSettingsAsync(null);
    private async void OpenModelSettings(object sender, RoutedEventArgs args) => await ViewSettingsAsync(ModelHeading);
    private async void OpenDataSettings(object sender, RoutedEventArgs args) => await ViewSettingsAsync(DataHeading);
    private async void OpenDatabaseSettings(object sender, RoutedEventArgs args) => await ViewSettingsAsync(DatabaseHeading);

    private async Task ViewSettingsAsync(FrameworkElement? heading)
    {
        if (pane?.Busy != false) return;
        var settings = pane.Settings;
        ProviderBox.Text = settings.Provider;
        ModelBox.Text = settings.ModelId;
        UrlBox.Text = settings.BaseUrl;
        ApiBox.SelectedItem = ApiBox.Items.OfType<ComboBoxItem>().FirstOrDefault(choice => (string)choice.Tag == settings.Api)
            ?? ApiBox.Items[0];
        KeyBox.Clear();
        ClearKey.IsChecked = false;
        ClearKey.IsEnabled = settings.ProtectedKey.Length > 0;
        RootBox.Text = settings.ResearchRoot;
        DatabaseBox.Text = string.Join(Environment.NewLine, settings.Geodatabases);
        RuntimeBox.Text = settings.RuntimeEntry;
        NodeBox.Text = settings.NodeExecutable;

        Conversation.Visibility = Visibility.Collapsed;
        SettingsError.Text = "";
        DatabaseDetected.Text = "";
        Settings.Visibility = Visibility.Visible;
        await Dispatcher.InvokeAsync(() =>
        {
            if (heading == null) Settings.ScrollToTop();
            else heading.BringIntoView();
        }, DispatcherPriority.Loaded);
        try
        {
            var detected = await pane.RefreshContextLabelsAsync();
            DatabaseDetected.Text = detected.geodatabases.Length == 0 ? "" : "已识别\n" + string.Join("\n", detected.geodatabases);
        }
        catch (Exception exception) { SettingsError.Text = exception.GetBaseException().Message; }
    }

    private void ReturnToChat(object sender, RoutedEventArgs args)
    {
        KeyBox.Clear();
        Settings.Visibility = Visibility.Collapsed;
        Conversation.Visibility = Visibility.Visible;
        PromptBox.Focus();
    }

    private async void SaveSettings(object sender, RoutedEventArgs args)
    {
        if (pane?.Busy != false) return;
        SaveButton.IsEnabled = false;
        try
        {
            var current = pane.Settings;
            var researchFolder = RootBox.Text.Trim();
            if (researchFolder.Length > 0 && !Directory.Exists(researchFolder))
                throw new ArgumentException("科研目录无法访问。");
            var databases = DatabaseBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var database in databases)
            {
                var valid = Path.GetExtension(database).ToLowerInvariant() switch
                {
                    ".gdb" => Directory.Exists(database),
                    ".sde" or ".geodatabase" => File.Exists(database),
                    _ => false
                };
                if (!valid) throw new ArgumentException("无法访问地理数据库 " + database);
            }
            var next = current with
            {
                Provider = ProviderBox.Text.Trim(),
                ModelId = ModelBox.Text.Trim(),
                BaseUrl = UrlBox.Text.Trim(),
                Api = ((ComboBoxItem)ApiBox.SelectedItem).Tag.ToString()!,
                ProtectedKey = ClearKey.IsChecked == true ? "" :
                    KeyBox.Password.Length > 0 ? AgentSettings.StoreKey(KeyBox.Password) : current.ProtectedKey,
                ResearchRoot = researchFolder,
                Geodatabases = databases,
                RuntimeEntry = RuntimeBox.Text.Trim(),
                NodeExecutable = NodeBox.Text.Trim()
            };
            if (next.ModelId.Length > 0 || next.BaseUrl.Length > 0) _ = next.Model();
            await pane.SaveSettingsAsync(next);
            ReturnToChat(sender, args);
        }
        catch (Exception exception) { SettingsError.Text = exception.GetBaseException().Message; }
        finally { SaveButton.IsEnabled = true; }
    }

    private void BrowseRoot(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "选择科研目录" };
        if (Directory.Exists(RootBox.Text)) dialog.InitialDirectory = RootBox.Text;
        if (dialog.ShowDialog() == true) RootBox.Text = dialog.FolderName;
    }

    private void BrowseFileDatabase(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "选择文件地理数据库（.gdb 文件夹）" };
        if (dialog.ShowDialog() == true) AppendDatabase(dialog.FolderName);
    }

    private void BrowseDatabaseConnection(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "选择地理数据库连接文件", Filter = "地理数据库|*.sde;*.geodatabase", Multiselect = true };
        if (dialog.ShowDialog() != true) return;
        foreach (var name in dialog.FileNames) AppendDatabase(name);
    }

    private void AppendDatabase(string path) =>
        DatabaseBox.Text = DatabaseBox.Text.TrimEnd() + (DatabaseBox.Text.Trim().Length == 0 ? "" : Environment.NewLine) + path;

    private void BrowseRuntime(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "选择 Pi 运行组件入口", Filter = "JavaScript 模块|*.mjs;*.js" };
        if (dialog.ShowDialog() == true) RuntimeBox.Text = dialog.FileName;
    }
}
