using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Hashiko.Presence;

public partial class InteractionDevice
{
    private DeviceSideWindow _sideWindow = null!;
    private TextBox _statusBox = null!;
    private bool _statusAutoRestore;

    private void BuildSidePanel()
    {
        var stack = new StackPanel();
        _statusBox = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 180,
            FontSize = 13, Background = Brushes.Transparent, Foreground = FloatingControlStyles.InkPrimary,
            BorderThickness = new Thickness(0), Padding = new Thickness(2, 2, 2, 6),
            Visibility = Visibility.Collapsed };
        stack.Children.Add(_statusBox); stack.Children.Add(_textPanel);
        _sideWindow = new DeviceSideWindow(this, stack);
        _sideWindow.DismissRequested += () =>
        {
            var typing = _textPanel.Visibility == Visibility.Visible;
            _textPanel.Visibility = Visibility.Collapsed;
            _statusBox.Clear(); _statusBox.Visibility = Visibility.Collapsed;
            _statusTimer.Stop(); _sideWindow.Hide();
            if (typing) EndInteractiveInput();
        };
        _sideWindow.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            CancelPttGesture();
            if (_textPanel.Visibility == Visibility.Visible)
            {
                if (!_textPending) ToggleTextPanel();
            }
            else { ClearStatus(); _statusTimer.Stop(); }
            e.Handled = true;
        };
        _sideWindow.MouseEnter += (_, _) => _statusTimer.Stop();
        _sideWindow.MouseLeave += (_, _) =>
        {
            if (_statusAutoRestore && _statusBox.Visibility == Visibility.Visible) _statusTimer.Start();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            var typing = _textPanel.Visibility == Visibility.Visible;
            _textPanel.Visibility = Visibility.Collapsed; _sideWindow.Hide();
            if (typing) EndInteractiveInput();
        };
    }
    private void RefreshSidePanel(bool activate = false)
    {
        var typing = _textPanel.Visibility == Visibility.Visible;
        if (!typing && _statusBox.Visibility != Visibility.Visible) { _sideWindow.Hide(); return; }
        if (IsVisible) _sideWindow.Present(activate && typing);
        _sideWindow.ApplyLanguage(typing);
    }
    private void ClearStatus()
    {
        _statusBox.Clear(); _statusBox.Visibility = Visibility.Collapsed;
        RefreshSidePanel();
    }
}
