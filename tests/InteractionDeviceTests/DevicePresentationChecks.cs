using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Hashiko;
using Hashiko.Presence;

internal static class DevicePresentationChecks
{
    private static T Field<T>(InteractionDevice device, string name) where T : class =>
        (T)typeof(InteractionDevice).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(device)!;
    private static void Expect(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static Window? SideContaining(InteractionDevice device, DependencyObject control) =>
        device.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible && Descendants<DependencyObject>(w).Contains(control));
    private static void Render(Window window, string path)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var stream = System.IO.File.Create(path); png.Save(stream);
    }

    public static int Run(string[] args)
    {
        Loc.Initialize("zh");
        var output = Array.IndexOf(args, "--render-dir");
        var directory = output >= 0 ? System.IO.Path.GetFullPath(args[output + 1]) : null;
        if (directory != null) System.IO.Directory.CreateDirectory(directory);
        var failed = 0; var passed = 0;
        void Case(string name, Action<InteractionDevice> check)
        {
            var device = new InteractionDevice { Left = 30, Top = 30, ShowActivated = false };
            try
            {
                device.Show(); device.SetLayoutPreferences("compact", 1); device.UpdateLayout();
                device.SetRouteLabel("HASHI6"); device.SetConnectionState("Hashiko", true);
                check(device); passed++; Console.WriteLine("PASS " + name);
            }
            catch (Exception error) { failed++; Console.Error.WriteLine("FAIL " + name + ": " + error.Message); }
            finally { device.Close(); }
        }
        Case("compact default", device =>
        {
            Expect(Math.Abs(device.ActualWidth - 84) < 2 && Math.Abs(device.ActualHeight - 159) < 2,
                $"default body must be half the prior width/height, got {device.ActualWidth}x{device.ActualHeight}");
            if (directory != null) Render(device, System.IO.Path.Combine(directory, "compact.png"));
        });
        Case("size preferences round-trip and clamp safely", device =>
        {
            foreach (var percent in new[] { 50, 100, 200 })
            {
                var saved = System.Text.Json.JsonSerializer.Serialize(new AppSettings { DeviceSizePercent = percent });
                var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(saved)!;
                Expect(loaded.DeviceSizePercent == percent, "serialized size preference was lost");
                device.SetLayoutPreferences("compact", 1, loaded.DeviceSizePercent); device.UpdateLayout();
                Expect(Math.Abs(device.ActualWidth - 84 * percent / 100d) < 2 &&
                    Math.Abs(device.ActualHeight - 159 * percent / 100d) < 2, "size slider did not resize the actual body");
            }
            Expect(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.DeviceSizePercent == 100,
                "old settings must gain the compact default");
            Expect(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"DeviceSizePercent":-1}""")!.DeviceSizePercent == 50 &&
                System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"DeviceSizePercent":999}""")!.DeviceSizePercent == 200,
                "invalid persisted sizes must stay within the supported range");
        });
        Case("side entry flips at screen edges and follows explicit resize", device =>
        {
            var area = SystemParameters.WorkArea;
            var dpi = VisualTreeHelper.GetDpi(device).DpiScaleX;
            var type = Field<Button>(device, "_typeButton");
            var input = Field<TextBox>(device, "_textBox");
            foreach (var right in new[] { false, true })
            {
                device.Place((int)Math.Round((right ? area.Right : area.Left) * dpi) -
                    (right ? device.PhysicalBounds.Width + 8 : -8), (int)Math.Round(area.Top * dpi) + 12, dpi);
                var before = device.PhysicalBounds;
                type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); device.UpdateLayout();
                var side = SideContaining(device, input)!;
                var x = side.PointToScreen(new Point()).X;
                var edge = side.PointToScreen(new Point(side.ActualWidth, 0)).X;
                Expect(device.PhysicalBounds == before && (right ? edge <= before.Left + 2 : x >= before.Right - 2),
                    "side entry must choose the free side without moving the body");
                input.Text = "retained across appearance changes";
                device.SetLayoutPreferences("compact", 1, right ? 200 : 50); device.UpdateLayout();
                var resized = device.PhysicalBounds;
                type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(device.PhysicalBounds == resized && input.Text.Length > 0 && !side.IsVisible,
                    "resizing and closing must retain the draft and the explicitly chosen body size");
            }
        });
        Case("icon-only actions keep accessible names", device =>
        {
            var type = Field<Button>(device, "_typeButton");
            Expect(!Descendants<TextBlock>(type).Any(t => !string.IsNullOrWhiteSpace(t.Text)),
                "keyboard action still renders redundant text");
            Expect(Field<TextBlock>(device, "_pttLabel").Text.Length == 0, "idle hold label is still visible");
            Expect(AutomationProperties.GetName(type) == Loc.T("device.type"), "keyboard action lost its accessible name");
            var ptt = (FrameworkElement)VisualTreeHelper.GetParent(Field<Ellipse>(device, "_pttFace"));
            Expect(AutomationProperties.GetName(ptt).Length > 0, "microphone action lost its accessible name");
        });
        Case("typing slides beside a stable body and retains draft", device =>
        {
            var before = device.PhysicalBounds;
            var type = Field<Button>(device, "_typeButton");
            type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); device.UpdateLayout();
            Expect(device.PhysicalBounds == before, "opening text entry changed the communicator body bounds");
            var input = Field<TextBox>(device, "_textBox");
            var side = SideContaining(device, input);
            Expect(side != null && input.IsVisible && input.FontSize >= 13, "text entry must have an independently readable side window");
            var anchorLeft = device.PointToScreen(new Point()).X;
            var anchorRight = device.PointToScreen(new Point(device.ActualWidth, 0)).X;
            var left = side!.PointToScreen(new Point()).X;
            var right = side.PointToScreen(new Point(side.ActualWidth, 0)).X;
            Expect(right <= anchorLeft + 2 || left >= anchorRight - 2, "side entry overlaps the body instead of opening beside it");
            input.Text = "草稿保持；侧向输入，不拉长机身。";
            if (directory != null) Render(side, System.IO.Path.Combine(directory, "text-side.png"));
            input.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(input), Environment.TickCount, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            Expect(!side.IsVisible && input.Text.Length > 0 && device.PhysicalBounds == before,
                "closing side entry must keep the draft and body geometry");
        });
        Case("long feedback is readable and does not enlarge the body", device =>
        {
            var before = device.PhysicalBounds;
            var message = string.Concat(Enumerable.Repeat("连接失败：请检查 Workbench 与 HASHI 实例绑定，完整错误必须可阅读。", 30));
            device.ShowStatus(message, autoRestore: false); device.UpdateLayout();
            var boxes = device.OwnedWindows.Cast<Window>().Where(w => w.IsVisible)
                .SelectMany(w => Descendants<TextBox>(w)).ToArray();
            var feedback = boxes.FirstOrDefault(t => t.Text == message && t.IsReadOnly);
            Expect(feedback != null && feedback.IsVisible && feedback.TextWrapping == TextWrapping.Wrap &&
                feedback.FontSize >= 13 && feedback.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
                "long feedback remains clipped into the device label");
            Expect(device.PhysicalBounds == before, "feedback must not stretch or move the body");
            if (directory != null) Render(Window.GetWindow(feedback!)!, System.IO.Path.Combine(directory, "feedback-side.png"));
        });
        Case("call button chrome remains circular", device =>
        {
            device.SetDesktopAvailable(true); device.UpdateLayout();
            foreach (var name in new[] { "_phoneButton", "_videoButton" })
            {
                var button = Field<Button>(device, name); button.ApplyTemplate();
                Expect(button.Template.FindName("Chrome", button) is Ellipse,
                    "round call button still uses rectangular hover chrome: " + name);
            }
        });
        Console.WriteLine($"Presentation scenarios: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}
