using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Hashiko.Presence;

/// <summary>Native AP setting surface for selecting a running or manual HASHI instance.</summary>
public static class HashiInstanceDialog
{
    public sealed class PickerHandle
    {
        public required Window Window { get; init; }
        public required ListBox ListBox { get; init; }
        public required TextBox InstanceBox { get; init; }
        public required TextBox UrlBox { get; init; }
        public required Button ConnectButton { get; init; }
        public required Button CancelButton { get; init; }
        public required ScrollViewer ContentScroll { get; init; }
        public required Action<IReadOnlyList<DiscoveredHashiInstance>> Populate { get; init; }
        public required Action<DiscoveredHashiInstance> SelectFromUser { get; init; }
        public required Action<DiscoveredHashiInstance> DoubleClickItem { get; init; }
        public bool Committed { get; internal set; }
    }

    public static bool TryShow(
        string currentInstanceId,
        string currentBaseUrl,
        out string instanceId,
        out string baseUrl,
        IReadOnlyList<DiscoveredHashiInstance>? initialDiscovered = null)
    {
        instanceId = "";
        baseUrl = "";

        var handle = CreateDialog(currentInstanceId, currentBaseUrl, initialDiscovered, autoScanOnLoad: true);
        if (handle.Window.ShowDialog() != true && !handle.Committed)
            return false;
        var selected = HashiInstanceBindingSnapshot.Create(handle.InstanceBox.Text, handle.UrlBox.Text);
        instanceId = selected.InstanceId;
        baseUrl = selected.BaseUrl;
        return true;
    }

    public static PickerHandle CreateDialog(
        string currentInstanceId,
        string currentBaseUrl,
        IReadOnlyList<DiscoveredHashiInstance>? initialDiscovered = null,
        bool autoScanOnLoad = true)
    {
        var window = new Window
        {
            Title = Loc.T("hashi.dialog.title"),
            Icon = Branding.ProductIdentity.WindowIcon(),
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            AllowsTransparency = false,
            Width = 468,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = FloatingControlStyles.Brush(0x10, 0x14, 0x1E),
            FontFamily = FloatingControlStyles.UiFont
        };
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Ideal);
        window.Resources[typeof(ScrollBar)] = FloatingControlStyles.ThinScrollBar;

        var outer = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = FloatingControlStyles.WindowSurface,
            BorderBrush = FloatingControlStyles.Brush(0x2D, 0x3A, 0x52),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            SnapsToDevicePixels = true
        };

        // DockPanel pins Header (top) and Cancel/Connect actions (bottom) while
        // the middle ScrollViewer scrolls gracefully on small or high-DPI screens.
        var dock = new DockPanel { LastChildFill = true };

        // Header
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true, Background = Brushes.Transparent };
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                try { window.DragMove(); } catch { }
        };

        var closeBtn = new Button
        {
            Width = 28,
            Height = 28,
            Style = FloatingControlStyles.GhostButton,
            ToolTip = Loc.T("hashi.dialog.cancel")
        };
        var closeIcon = CommunicatorIcons.Create("close", 13);
        closeIcon.Stroke = FloatingControlStyles.InkSecondary;
        closeBtn.Content = closeIcon;
        AutomationProperties.SetName(closeBtn, Loc.T("hashi.dialog.cancel"));
        closeBtn.Click += (_, _) => CloseDialog(window, false);
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var rescanButton = new Button
        {
            Content = Loc.T("quick.scan"),
            Height = 28,
            FontSize = 11.5,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 0, 6, 0),
            Style = FloatingControlStyles.Button
        };
        DockPanel.SetDock(rescanButton, Dock.Right);
        header.Children.Add(rescanButton);

        header.Children.Add(new TextBlock
        {
            Text = Loc.T("hashi.dialog.title"),
            FontFamily = FloatingControlStyles.DisplayFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = FloatingControlStyles.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        // Action footer pinned at bottom so Connect / Cancel are always reachable
        var actions = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        actions.ColumnDefinitions.Add(new ColumnDefinition());

        var cancel = new Button
        {
            Content = Loc.T("hashi.dialog.cancel"),
            Height = 36,
            FontSize = 12.5,
            Style = FloatingControlStyles.Button,
            IsCancel = true
        };
        cancel.Click += (_, _) => CloseDialog(window, false);

        var connect = new Button
        {
            Content = Loc.T("hashi.dialog.connect"),
            Height = 36,
            FontSize = 12.5,
            Style = FloatingControlStyles.PrimaryButton,
            IsDefault = true
        };
        Grid.SetColumn(connect, 2);
        actions.Children.Add(cancel);
        actions.Children.Add(connect);
        DockPanel.SetDock(actions, Dock.Bottom);
        dock.Children.Add(actions);

        // Scrollable middle content
        var bodyStack = new StackPanel();
        var scanStatus = new TextBlock
        {
            Text = Loc.T("hashi.dialog.scanning"),
            FontSize = 11.5,
            Foreground = FloatingControlStyles.InkSecondary,
            Margin = new Thickness(2, 0, 0, 8)
        };
        bodyStack.Children.Add(scanStatus);

        var listBox = new ListBox
        {
            Height = 160,
            Background = FloatingControlStyles.Brush(0x13, 0x18, 0x24),
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);
        listBox.ItemContainerStyle = (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBoxItem">
          <Setter Property="Margin" Value="0,2"/>
          <Setter Property="Padding" Value="0"/>
          <Setter Property="Background" Value="Transparent"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Border x:Name="Card" Background="#192030" BorderBrush="#253046" BorderThickness="1" CornerRadius="10" Padding="10,8">
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Card" Property="Background" Value="#212B40"/>
                    <Setter TargetName="Card" Property="BorderBrush" Value="#3D4E70"/>
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="Card" Property="Background" Value="#182C33"/>
                    <Setter TargetName="Card" Property="BorderBrush" Value="#34D399"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);
        bodyStack.Children.Add(listBox);

        var manualCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = FloatingControlStyles.CardSurface,
            BorderBrush = FloatingControlStyles.SubtleBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var manualStack = new StackPanel();
        manualStack.Children.Add(new TextBlock
        {
            Text = Loc.T("hashi.dialog.manual_hint"),
            FontSize = 11,
            Foreground = FloatingControlStyles.InkMuted,
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });

        var inputs = new Grid();
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.8, GridUnitType.Star) });

        var instanceBox = new TextBox
        {
            Text = currentInstanceId ?? "",
            Height = 34,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = FloatingControlStyles.DarkTextBox
        };
        var urlBox = new TextBox
        {
            Text = currentBaseUrl ?? "",
            Height = 34,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = FloatingControlStyles.DarkTextBox
        };

        var idGroup = new StackPanel();
        idGroup.Children.Add(new TextBlock
        {
            Text = Loc.T("hashi.dialog.instance"),
            FontSize = 10.5,
            Foreground = FloatingControlStyles.InkMuted,
            Margin = new Thickness(2, 0, 0, 3)
        });
        idGroup.Children.Add(instanceBox);

        var urlGroup = new StackPanel();
        urlGroup.Children.Add(new TextBlock
        {
            Text = Loc.T("hashi.dialog.url"),
            FontSize = 10.5,
            Foreground = FloatingControlStyles.InkMuted,
            Margin = new Thickness(2, 0, 0, 3)
        });
        urlGroup.Children.Add(urlBox);
        Grid.SetColumn(urlGroup, 2);

        inputs.Children.Add(idGroup);
        inputs.Children.Add(urlGroup);
        manualStack.Children.Add(inputs);
        manualCard.Child = manualStack;
        bodyStack.Children.Add(manualCard);

        var errorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = FloatingControlStyles.Brush(0xFC, 0xA5, 0xA5),
            Margin = new Thickness(2, 2, 2, 2),
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };
        bodyStack.Children.Add(errorText);

        var scroll = new ScrollViewer
        {
            Content = bodyStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        dock.Children.Add(scroll);

        outer.Child = dock;
        window.Content = outer;

        PickerHandle? handleRef = null;
        var suppressListSync = false;

        void CommitAndClose()
        {
            if (!HashiInstanceBindingSnapshot.TryCreate(instanceBox.Text, urlBox.Text, out var binding) ||
                !binding.IsConfigured)
            {
                errorText.Text = Loc.T("hashi.dialog.invalid");
                errorText.Visibility = Visibility.Visible;
                return;
            }
            errorText.Visibility = Visibility.Collapsed;
            instanceBox.Text = binding.InstanceId;
            urlBox.Text = binding.BaseUrl;
            if (handleRef != null) handleRef.Committed = true;
            CloseDialog(window, true);
        }

        void ApplyUserSelection(DiscoveredHashiInstance item)
        {
            instanceBox.Text = item.InstanceId;
            urlBox.Text = item.BaseUrl;
            errorText.Visibility = Visibility.Collapsed;
        }

        ListBoxItem MakeItem(DiscoveredHashiInstance entry)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = entry.Status == HashiDiscoveryStatus.Ready
                    ? FloatingControlStyles.Brush(0x22, 0xC5, 0x5E)
                    : FloatingControlStyles.Brush(0xF5, 0x9E, 0x0B)
            };
            row.Children.Add(dot);

            var meta = new StackPanel();
            meta.Children.Add(new TextBlock
            {
                Text = entry.FormatSummary(),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = FloatingControlStyles.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            meta.Children.Add(new TextBlock
            {
                Text = entry.BaseUrl,
                FontSize = 11,
                Foreground = FloatingControlStyles.InkMuted,
                Margin = new Thickness(0, 1, 0, 0)
            });
            Grid.SetColumn(meta, 1);
            row.Children.Add(meta);

            var envPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = entry.Environment == "WSL"
                    ? FloatingControlStyles.Brush(0x1B, 0x2B, 0x45)
                    : FloatingControlStyles.Brush(0x23, 0x29, 0x3B),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = entry.Environment,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = entry.Environment == "WSL"
                        ? FloatingControlStyles.Brush(0x7D, 0xD3, 0xFC)
                        : FloatingControlStyles.InkSecondary
                }
            };
            Grid.SetColumn(envPill, 2);
            row.Children.Add(envPill);

            var lbi = new ListBoxItem { Content = row, Tag = entry };
            lbi.PreviewMouseLeftButtonUp += (_, _) => ApplyUserSelection(entry);
            return lbi;
        }

        // Scan results update the list without ever overwriting the user's manual inputs.
        void Populate(IReadOnlyList<DiscoveredHashiInstance> items)
        {
            suppressListSync = true;
            try
            {
                listBox.Items.Clear();
                foreach (var entry in items)
                    listBox.Items.Add(MakeItem(entry));
                var currentId = instanceBox.Text.Trim();
                var currentUrl = urlBox.Text.Trim();
                var matched = items.FirstOrDefault(x =>
                    currentId.Length > 0 && currentUrl.Length > 0 &&
                    string.Equals(x.InstanceId, currentId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.BaseUrl, currentUrl, StringComparison.OrdinalIgnoreCase));
                if (matched != null)
                {
                    var idx = listBox.Items.Cast<ListBoxItem>()
                        .ToList()
                        .FindIndex(x => ReferenceEquals(x.Tag, matched));
                    if (idx >= 0) listBox.SelectedIndex = idx;
                }
            }
            finally { suppressListSync = false; }
            scanStatus.Text = items.Count > 0
                ? Loc.T("hashi.scan.found", items.Count)
                : Loc.T("hashi.scan.none");
        }

        listBox.SelectionChanged += (_, _) =>
        {
            if (suppressListSync) return;
            if (listBox.SelectedItem is ListBoxItem { Tag: DiscoveredHashiInstance item })
                ApplyUserSelection(item);
        };
        listBox.MouseDoubleClick += (_, _) =>
        {
            if (listBox.SelectedItem is ListBoxItem { Tag: DiscoveredHashiInstance item })
            {
                ApplyUserSelection(item);
                CommitAndClose();
            }
        };
        connect.Click += (_, _) => CommitAndClose();

        void ClampToWorkingArea()
        {
            var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            var work = screen.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(window);
            var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            window.MaxWidth = Math.Max(320, work.Width / scaleX - 24);
            window.MaxHeight = Math.Max(260, work.Height / scaleY - 24);
            window.Width = Math.Min(468, window.MaxWidth);
        }

        CancellationTokenSource? activeScan = null;
        var closed = false;
        async Task RunScanAsync()
        {
            activeScan?.Cancel();
            activeScan?.Dispose();
            var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            activeScan = cts;
            rescanButton.IsEnabled = false;
            scanStatus.Text = Loc.T("hashi.dialog.scanning");
            try
            {
                using var discovery = new HashiInstanceDiscovery();
                var results = await discovery.ScanAsync(urlBox.Text.Trim(), cts.Token);
                if (!closed && !cts.IsCancellationRequested)
                    Populate(results);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (!closed) rescanButton.IsEnabled = true;
            }
        }

        if (initialDiscovered is { Count: > 0 }) Populate(initialDiscovered);
        rescanButton.Click += (_, _) => _ = RunScanAsync();
        window.Loaded += (_, _) =>
        {
            ClampToWorkingArea();
            if (autoScanOnLoad) _ = RunScanAsync();
        };
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            Native.AddExStyles(hwnd, Native.WS_EX_TOOLWINDOW);
            ClampToWorkingArea();
        };
        window.SizeChanged += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var dpi = VisualTreeHelper.GetDpi(window);
            var w = (int)Math.Ceiling(Math.Max(1, window.ActualWidth) * dpi.DpiScaleX);
            var h = (int)Math.Ceiling(Math.Max(1, window.ActualHeight) * dpi.DpiScaleY);
            Native.SetRoundedRegion(hwnd, w, h, (int)Math.Round(18 * dpi.DpiScaleX));
        };
        window.Closed += (_, _) =>
        {
            closed = true;
            activeScan?.Cancel();
            activeScan?.Dispose();
        };

        handleRef = new PickerHandle
        {
            Window = window,
            ListBox = listBox,
            InstanceBox = instanceBox,
            UrlBox = urlBox,
            ConnectButton = connect,
            CancelButton = cancel,
            ContentScroll = scroll,
            Populate = Populate,
            SelectFromUser = ApplyUserSelection,
            DoubleClickItem = item =>
            {
                ApplyUserSelection(item);
                CommitAndClose();
            }
        };
        return handleRef;
    }

    private static void CloseDialog(Window window, bool result)
    {
        try { window.DialogResult = result; }
        catch { window.Close(); }
    }
}
