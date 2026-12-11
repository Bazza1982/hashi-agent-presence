using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Hashiko.Presence;

public enum SafeVoiceChoice { Discard, Confirm, Keep }

/// <summary>Modern floating confirmation sheet for Safe Voice transcripts.</summary>
public sealed class SafeVoiceConfirmWindow : Window
{
    private readonly InteractionDevice? _anchor;
    private readonly Button _sendButton;
    private readonly Button _discardButton;
    private readonly Button _keepButton;
    private readonly TextBlock _keepError;
    private bool _finished;

    public Func<bool>? KeepRequested { get; set; }
    public SafeVoiceChoice Choice { get; private set; } = SafeVoiceChoice.Discard;
    public bool Approved => Choice == SafeVoiceChoice.Confirm;
    internal Button SendButton => _sendButton;
    internal Button DiscardButton => _discardButton;

    public SafeVoiceConfirmWindow(InteractionDevice? anchor, string transcript)
    {
        _anchor = anchor;
        Title = Loc.T("device.voice_confirmation.title");
        Icon = Branding.ProductIdentity.WindowIcon();
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Width = 396;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = FloatingControlStyles.Brush(0x10, 0x14, 0x1E);
        FontFamily = FloatingControlStyles.UiFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Resources[typeof(ScrollBar)] = FloatingControlStyles.ThinScrollBar;
        if (anchor != null && anchor.IsVisible) Owner = anchor;

        var outer = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = FloatingControlStyles.WindowSurface,
            BorderBrush = FloatingControlStyles.Brush(0x2D, 0x3A, 0x52),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            SnapsToDevicePixels = true
        };

        var root = new StackPanel();

        // Top draggable header bar
        var header = new Grid { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                try { DragMove(); } catch { }
        };

        var micBadge = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(10),
            Background = FloatingControlStyles.Brush(0x11, 0x2B, 0x23),
            BorderBrush = FloatingControlStyles.Brush(0x23, 0x5E, 0x4B),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var micIcon = CommunicatorIcons.Create("microphone", 16);
        micIcon.Stroke = FloatingControlStyles.AccentMintGlow;
        micIcon.StrokeThickness = 1.8;
        micIcon.HorizontalAlignment = HorizontalAlignment.Center;
        micIcon.VerticalAlignment = VerticalAlignment.Center;
        micBadge.Child = micIcon;
        header.Children.Add(micBadge);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = Loc.T("device.voice_confirmation.title"),
            FontFamily = FloatingControlStyles.DisplayFont,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = FloatingControlStyles.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = FloatingControlStyles.Brush(0x16, 0x2B, 0x26),
            BorderBrush = FloatingControlStyles.Brush(0x23, 0x56, 0x46),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Loc.T("device.voice_confirmation.badge"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = FloatingControlStyles.AccentMintGlow
            }
        };
        titleRow.Children.Add(pill);
        titleStack.Children.Add(titleRow);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        var closeBtn = new Button
        {
            Width = 28,
            Height = 28,
            Style = FloatingControlStyles.GhostButton,
            ToolTip = Loc.T("device.voice_confirmation.discard"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeIcon = CommunicatorIcons.Create("close", 13);
        closeIcon.Stroke = FloatingControlStyles.InkSecondary;
        closeBtn.Content = closeIcon;
        AutomationProperties.SetName(closeBtn, Loc.T("device.voice_confirmation.discard"));
        closeBtn.Click += (_, _) => Finish(SafeVoiceChoice.Discard);
        Grid.SetColumn(closeBtn, 2);
        header.Children.Add(closeBtn);
        root.Children.Add(header);

        // Transcript quote card with left mint rail
        var quoteCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = FloatingControlStyles.Brush(0x16, 0x1D, 0x2B),
            BorderBrush = FloatingControlStyles.Brush(0x26, 0x32, 0x48),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 11, 12, 11),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var quoteGrid = new Grid();
        quoteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        quoteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        quoteGrid.ColumnDefinitions.Add(new ColumnDefinition());

        var accentRail = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = FloatingControlStyles.VerticalGradient(
                Color.FromRgb(0x34, 0xD3, 0x99),
                Color.FromRgb(0x05, 0x96, 0x69)),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        quoteGrid.Children.Add(accentRail);

        var transcriptBox = new TextBox
        {
            Text = (transcript ?? "").Trim(),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 180,
            FontSize = 15,
            FontFamily = FloatingControlStyles.UiFont,
            Foreground = FloatingControlStyles.InkPrimary,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            CaretBrush = Brushes.Transparent,
            SelectionBrush = FloatingControlStyles.Brush(0x24, 0x5E, 0x4D)
        };
        AutomationProperties.SetName(transcriptBox, Loc.T("device.voice_confirmation.title"));
        Grid.SetColumn(transcriptBox, 2);
        quoteGrid.Children.Add(transcriptBox);
        quoteCard.Child = quoteGrid;
        root.Children.Add(quoteCard);

        // Subtle keyboard hint
        root.Children.Add(new TextBlock
        {
            Text = Loc.T("device.voice_confirmation.hint"),
            FontSize = 11,
            Foreground = FloatingControlStyles.InkMuted,
            Margin = new Thickness(2, 0, 2, 14),
            TextWrapping = TextWrapping.Wrap
        });

        _keepError = new TextBlock
        {
            Text = Loc.T("device.voice_confirmation.save_failed"),
            Foreground = FloatingControlStyles.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10),
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(_keepError);

        // Action bar
        var actions = new Grid();
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        actions.ColumnDefinitions.Add(new ColumnDefinition());

        _discardButton = new Button
        {
            Content = Loc.T("device.voice_confirmation.discard"),
            Height = 38,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Style = FloatingControlStyles.DangerButton,
            IsCancel = true
        };
        AutomationProperties.SetName(_discardButton, Loc.T("device.voice_confirmation.discard"));
        _discardButton.Click += (_, _) => Finish(SafeVoiceChoice.Discard);

        _keepButton = new Button
        {
            Content = Loc.T("device.voice_confirmation.keep"),
            Height = 38,
            FontSize = 12,
            Style = FloatingControlStyles.GhostButton
        };
        AutomationProperties.SetName(_keepButton, Loc.T("device.voice_confirmation.keep"));
        _keepButton.Click += (_, _) => TryKeep();
        Grid.SetColumn(_keepButton, 2);

        var sendContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var checkIcon = CommunicatorIcons.Create("check", 14);
        checkIcon.Stroke = Brushes.White;
        checkIcon.StrokeThickness = 2.0;
        checkIcon.Margin = new Thickness(0, 0, 6, 0);
        sendContent.Children.Add(checkIcon);
        sendContent.Children.Add(new TextBlock
        {
            Text = Loc.T("device.send"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        });

        _sendButton = new Button
        {
            Content = sendContent,
            Height = 38,
            Style = FloatingControlStyles.PrimaryButton,
            IsDefault = true
        };
        AutomationProperties.SetName(_sendButton, Loc.T("device.send"));
        _sendButton.Click += (_, _) => Finish(SafeVoiceChoice.Confirm);
        Grid.SetColumn(_sendButton, 4);

        actions.Children.Add(_discardButton);
        actions.Children.Add(_keepButton);
        actions.Children.Add(_sendButton);
        root.Children.Add(actions);

        outer.Child = root;
        Content = outer;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.AddExStyles(hwnd, Native.WS_EX_TOOLWINDOW);
            PlaceNearAnchor();
        };
        Loaded += (_, _) => _sendButton.Focus();
        SizeChanged += (_, _) => ApplyRoundedRegion();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Finish(SafeVoiceChoice.Discard);
            }
            else if (e.Key == Key.Enter)
            {
                if (ReferenceEquals(Keyboard.FocusedElement, _discardButton) ||
                    ReferenceEquals(Keyboard.FocusedElement, closeBtn))
                {
                    e.Handled = true;
                    Finish(SafeVoiceChoice.Discard);
                }
                else if (ReferenceEquals(Keyboard.FocusedElement, _keepButton))
                {
                    e.Handled = true;
                    TryKeep();
                }
            }
        };
    }

    private void TryKeep()
    {
        if (_finished) return;
        if (KeepRequested?.Invoke() == false)
        {
            _keepError.Visibility = Visibility.Visible;
            return;
        }
        Finish(SafeVoiceChoice.Keep);
    }

    private void Finish(SafeVoiceChoice choice)
    {
        if (_finished) return;
        _finished = true;
        _sendButton.IsEnabled = false;
        _discardButton.IsEnabled = false;
        _keepButton.IsEnabled = false;
        Choice = choice;
        try { DialogResult = choice == SafeVoiceChoice.Confirm; }
        catch { Close(); }
    }

    private void PlaceNearAnchor()
    {
        UpdateLayout();
        var bounds = _anchor is { IsVisible: true } ? _anchor.PhysicalBounds : System.Drawing.Rectangle.Empty;
        var screen = bounds.Width > 0
            ? System.Windows.Forms.Screen.FromRectangle(bounds)
            : System.Windows.Forms.Screen.PrimaryScreen!;
        var work = screen.WorkingArea;
        var dpi = Native.GetMonitorScaleAt(work.Left + work.Width / 2, work.Top + work.Height / 2);
        var w = Math.Min(work.Width - 24, (int)Math.Round(ActualWidth * dpi));
        var h = Math.Min(work.Height - 24, (int)Math.Ceiling(ActualHeight * dpi));
        int x, y;
        if (bounds.Width > 0 && bounds.Left >= work.Left && bounds.Right <= work.Right)
        {
            x = bounds.Left - w - 12;
            if (x < work.Left + 8) x = bounds.Right + 12;
            x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - w - 8));
            y = Math.Clamp(bounds.Top, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - h - 8));
        }
        else
        {
            x = work.Left + (work.Width - w) / 2;
            y = work.Top + (work.Height - h) / 2;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, w, h, 0);
        Native.SetRoundedRegion(hwnd, w, h, (int)Math.Round(18 * dpi));
    }

    private void ApplyRoundedRegion()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Ceiling(Math.Max(1, ActualWidth) * dpi.DpiScaleX);
        var h = (int)Math.Ceiling(Math.Max(1, ActualHeight) * dpi.DpiScaleY);
        Native.SetRoundedRegion(hwnd, w, h, (int)Math.Round(18 * dpi.DpiScaleX));
    }
}
