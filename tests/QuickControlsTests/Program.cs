using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Hashiko;
using Hashiko.Presence;

internal static class Program
{
    private static int _checks;
    private static void Expect(bool value, string message) { _checks++; if (!value) throw new Exception(message); }
    private static readonly JsonObject Snapshot = JsonNode.Parse("""
    {"ok":true,"controls_version":1,"instance_id":"TEST","route_revision":7,"agent_id":"actual-agent",
     "online":true,"busy":false,"configuration_version":"revision",
     "agents":[{"id":"actual-agent","name":"Actual Agent","available":true}],
     "configuration":{"engine":"custom-engine","provider":"","model":"model-A","effort":"special","mode":"fixed"},
     "commands":{"backend":true,"model":true,"effort":true},
     "backend_catalogue":{"ok":true,"backends":{"custom-engine":{"label":"Custom Engine","available":true,
     "models":["model-A","model-B"],"default_model":"model-A","model_efforts":{"model-A":["special"],"model-B":[]}}}},
     "instances":[{"id":"TEST","name":"TEST","base_url":"http://127.0.0.1:18804"}]}
    """)!.AsObject();
    private sealed class Handler : HttpMessageHandler
    {
        public int Posts;
        public bool WrongIdentity;
        public bool Persisted = false;
        public JsonObject? Submitted;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            JsonObject data;
            if (request.RequestUri!.AbsolutePath == "/api/health") data = new() { ["instance_id"] = WrongIdentity ? "OTHER" : "TEST" };
            else
            {
                Expect(request.Headers.GetValues("X-AP-Token").Single() == "private-token-for-test", "missing existing AP token");
                data = (JsonObject)Snapshot.DeepClone();
                if (request.Method == HttpMethod.Post)
                {
                    Posts++; Submitted = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
                    data["persisted"] = Persisted;
                }
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(data.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
    private static async Task ClientChecks()
    {
        var h = new Handler();
        using var http = new HttpClient(h);
        using var client = new HashiControlClient(http, () => "private-token-for-test");
        var binding = HashiInstanceBindingSnapshot.Create("TEST", "http://127.0.0.1:18804");
        var state = await client.ReadAsync(binding);
        Expect(state.AgentId == "actual-agent", "Agent was confused with a character package");
        Expect(state.BackendChoices.Single().Engine == "custom-engine", "backend options were hardcoded");
        Expect(state.Efforts.Single().Value == "special", "effort options were hardcoded");
        state.Configuration["model"] = "model-B";
        Expect(state.Efforts.Count == 0, "an explicit empty effort list acquired defaults");
        state.Configuration["model"] = "model-A";
        try { await client.ApplyAsync(binding, state, "effort", "special"); throw new Exception("unconfirmed save reported success"); }
        catch (HashiControlException e) { Expect(e.Code == "control_persistence_unconfirmed", "wrong unconfirmed save result"); }
        Expect(h.Submitted!["agent_id"]!.GetValue<string>() == "actual-agent", "write did not freeze target Agent");
        Expect(h.Submitted!["route_revision"]!.GetValue<int>() == 7, "route revision was not sent");
        Expect(h.Posts == 1, "unconfirmed write was replayed");
        h.WrongIdentity = true;
        try { await client.ApplyAsync(binding, state, "effort", "special"); throw new Exception("wrong instance accepted"); }
        catch (HashiIngressException) { Expect(h.Posts == 1, "write reached a mismatched instance"); }
    }
    private static T Field<T>(object o, string name) where T : class => (T)o.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    private delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    private static int Order(IntPtr hwnd)
    {
        var index = 0; var found = int.MaxValue;
        EnumWindows((h, _) => { if (h == hwnd) found = index; index++; return true; }, IntPtr.Zero);
        return found;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    private static void WindowChecks()
    {
        var originalForeground = Native.GetForegroundWindow();
        GetCursorPos(out var originalCursor);
        var device = new InteractionDevice();
        QuickControlWindow? panel = null; Window? cover = null;
        try
        {
            device.Show(); device.Place(-10000, -10000, 1);
            var before = device.PhysicalBounds;
            var ptt = 0; var gear = 0; var hide = 0;
            device.PttStarted += () => ptt++;
            device.QuickControlsRequested += () => gear++;
            device.CompanionVisibilityRequested += () => hide++;
            Field<Button>(device, "_quickSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Field<Button>(device, "_hideCompanion").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(gear == 1 && hide == 1 && ptt == 0, "quick buttons interfered with PTT");
            panel = new QuickControlWindow(device);
            panel.Render(new HashiQuickSnapshot((JsonObject)Snapshot.DeepClone()),
                HashiInstanceBindingSnapshot.Create("TEST", "http://127.0.0.1:18804"), true, false, false);
            panel.Show(); panel.UpdateLayout();
            Expect(device.PhysicalBounds == before, "opening panel resized the communicator");
            Expect(panel.Width == 300 && panel.Topmost, "panel did not retain compact topmost geometry");
            var r = Native.GetWindowRect(new WindowInteropHelper(panel).Handle);
            Expect(r.Right > r.Left && r.Bottom > r.Top, "panel has no native bounds");
            var outside = Field<object>(panel, "_outside");
            var hook = (IntPtr)outside.GetType().GetField("_hook", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(outside)!;
            Expect(hook != IntPtr.Zero, "outside-click observer did not attach");
            cover = new Window { Width = 150, Height = 150, ShowActivated = false, Topmost = true, Title = "HAP test cover" };
            cover.Show();
            var other = new WindowInteropHelper(cover).Handle;
            var work = System.Windows.Forms.Screen.FromRectangle(before).WorkingArea;
            var panelRect = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            var outsidePoint = new[]
            {
                new System.Drawing.Point(work.Left + 75, work.Top + 75),
                new System.Drawing.Point(work.Right - 75, work.Top + 75),
                new System.Drawing.Point(work.Left + 75, work.Bottom - 75),
                new System.Drawing.Point(work.Right - 75, work.Bottom - 75)
            }.First(point => !before.Contains(point) && !panelRect.Contains(point));
            Native.SetWindowPos(other, Native.HWND_TOPMOST, outsidePoint.X - 75, outsidePoint.Y - 75, 150, 150, Native.SWP_NOACTIVATE);
            Expect(!before.Contains(outsidePoint) && !panelRect.Contains(outsidePoint), "outside-click fixture overlaps a tested window");
            SetCursorPos(outsidePoint.X, outsidePoint.Y); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            Pump(150);
            Expect(!panel.IsVisible, "a short outside click did not close the panel");
            panel = null;
            Pump(1300);
            Expect(Native.IsTopmost(device.WindowHwnd), "communicator lost its native topmost bit");
            Expect(Order(device.WindowHwnd) < Order(other), "communicator stayed beneath another topmost window");
            cover.Activate(); Pump(150);
            device.Place(400, 80, 1); device.UpdateLayout(); Pump(150);
            var quickButton = Field<Button>(device, "_quickSettings");

            var click = quickButton.PointToScreen(new Point(quickButton.ActualWidth / 2, quickButton.ActualHeight / 2));
            var expectedGear = gear + 1;
            _ = Task.Run(async () => {
                SetCursorPos((int)click.X, (int)click.Y);
                await Task.Delay(60); mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(60); mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            });
            Pump(600);
            Expect(gear == expectedGear, "a native mouse click did not activate the gear");
            var dragStart = device.PhysicalBounds;
            var dragGrip = Field<FrameworkElement>(device, "_moveGrip");
            var dragPoint = dragGrip.PointToScreen(new Point(dragGrip.ActualWidth / 2, dragGrip.ActualHeight / 2));
            _ = Task.Run(async () => {
                SetCursorPos((int)Math.Round(dragPoint.X), (int)Math.Round(dragPoint.Y));
                await Task.Delay(60); mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(60); SetCursorPos((int)Math.Round(dragPoint.X) + 24, (int)Math.Round(dragPoint.Y));
                await Task.Delay(80); mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            });
            Pump(600);
            Expect(device.PhysicalBounds.X == dragStart.X + 24 && device.PhysicalBounds.Size == dragStart.Size,
                "dragging changed the communicator size or failed to move it");
        }
        finally
        {
            panel?.Close(); cover?.Close(); device.Close();
            SetCursorPos(originalCursor.X, originalCursor.Y);
            if (originalForeground != IntPtr.Zero && Native.IsWindow(originalForeground)) Native.SetForegroundWindow(originalForeground);
        }
    }

    private static void DialogAndInstanceSelectorChecks()
    {
        Loc.Initialize("zh");
        // 1. SafeVoiceConfirmWindow keyboard semantics & single-submit guard
        {
            var dlg = new SafeVoiceConfirmWindow(null, "测试转写");
            dlg.ShowActivated = true;
            dlg.Left = -10000; dlg.Top = -10000;
            dlg.Show(); dlg.UpdateLayout();
            var discard = Field<Button>(dlg, "_discardButton");
            var send = Field<Button>(dlg, "_sendButton");
            Expect(send.IsDefault && discard.IsCancel, "Safe Voice must rely on native WPF IsDefault/IsCancel buttons");
            discard.Focus();
            System.Windows.Input.Keyboard.Focus(discard);
            Expect(ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, discard), "Discard button should accept focus");
            dlg.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(dlg)!, Environment.TickCount, System.Windows.Input.Key.Enter)
            { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Expect(!dlg.Approved && !send.IsEnabled && !discard.IsEnabled, "Enter while Discard is focused must discard, not send");
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(!dlg.Approved, "Repeated send click after decision must not override discard");
            if (dlg.IsVisible) dlg.Close();
        }
        {
            var dlg = new SafeVoiceConfirmWindow(null, "测试发送");
            dlg.ShowActivated = false;
            dlg.Left = -10000; dlg.Top = -10000;
            dlg.Show(); dlg.UpdateLayout();
            var send = Field<Button>(dlg, "_sendButton");
            var discard = Field<Button>(dlg, "_discardButton");
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(dlg.Approved && !send.IsEnabled && !discard.IsEnabled, "Send button must approve and lock against double submit");
            discard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(dlg.Approved, "Late discard click after send must not flip decision");
            if (dlg.IsVisible) dlg.Close();
        }
        {
            var dlg = new SafeVoiceConfirmWindow(null, "测试 Esc");
            dlg.ShowActivated = false;
            dlg.Left = -10000; dlg.Top = -10000;
            dlg.Show(); dlg.UpdateLayout();
            dlg.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(dlg)!, Environment.TickCount, System.Windows.Input.Key.Escape)
            { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Expect(!dlg.Approved, "Esc must always discard");
            if (dlg.IsVisible) dlg.Close();
        }

        {
            var dlg = new SafeVoiceConfirmWindow(null, "保存的转写");
            dlg.ShowActivated = false;
            dlg.Left = -10000; dlg.Top = -10000;
            dlg.KeepRequested = () => false;
            dlg.Show(); dlg.UpdateLayout();
            var keep = Field<Button>(dlg, "_keepButton");
            var send = Field<Button>(dlg, "_sendButton");
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(dlg.IsVisible && send.IsEnabled && !dlg.Approved,
                "failed draft persistence must keep the transcript visible");
            dlg.KeepRequested = () => true;
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(dlg.Choice == SafeVoiceChoice.Keep && !dlg.Approved && !send.IsEnabled && !keep.IsEnabled,
                "keep must finish without sending or discarding");
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(dlg.Choice == SafeVoiceChoice.Keep, "late send must not override keep");
            if (dlg.IsVisible) dlg.Close();
        }

        // 2. HashiInstanceDialog: scan never overwrites manual input; user click updates; small screen keeps Connect/Cancel visible
        {
            var picker = HashiInstanceDialog.CreateDialog("", "", autoScanOnLoad: false);
            picker.Window.ShowActivated = false;
            picker.Window.Left = -10000; picker.Window.Top = -10000;
            picker.Window.Show(); picker.Window.UpdateLayout();
            try
            {
                picker.InstanceBox.Text = "HASHI9";
                picker.UrlBox.Text = "http://127.0.0.1:19999";
                var found = new[]
                {
                    new DiscoveredHashiInstance("HASHI1", "http://127.0.0.1:18800", HashiDiscoveryStatus.Ready, "WSL", "小夏", true, 1),
                    new DiscoveredHashiInstance("HASHI6", "http://127.0.0.1:18810", HashiDiscoveryStatus.Ready, "Windows", "诗涵", true, 1)
                };
                picker.Populate(found);
                Expect(picker.ListBox.Items.Count == 2, "Scan results must still populate discovered list");
                Expect(picker.InstanceBox.Text == "HASHI9" && picker.UrlBox.Text == "http://127.0.0.1:19999",
                    "Background scan must never overwrite manual instance inputs");

                picker.SelectFromUser(found[0]);
                Expect(picker.InstanceBox.Text == "HASHI1" && picker.UrlBox.Text == "http://127.0.0.1:18800",
                    "Explicit user click must update inputs");

                // Simulate tight vertical space (small screen / 200% DPI)
                picker.Window.MaxHeight = 320;
                picker.Window.UpdateLayout();
                var connectRect = picker.ConnectButton.TransformToAncestor(picker.Window)
                    .TransformBounds(new Rect(0, 0, picker.ConnectButton.ActualWidth, picker.ConnectButton.ActualHeight));
                var cancelRect = picker.CancelButton.TransformToAncestor(picker.Window)
                    .TransformBounds(new Rect(0, 0, picker.CancelButton.ActualWidth, picker.CancelButton.ActualHeight));
                Expect(connectRect.Bottom <= picker.Window.ActualHeight + 1 && cancelRect.Bottom <= picker.Window.ActualHeight + 1,
                    $"Connect/Cancel buttons must stay visible on small/high-DPI screens (connect bottom={connectRect.Bottom}, h={picker.Window.ActualHeight})");
                Expect(picker.ContentScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
                    "Picker middle content must scroll when height is constrained");

                picker.DoubleClickItem(found[1]);
                Expect(picker.Committed && picker.InstanceBox.Text == "HASHI6" && picker.UrlBox.Text == "http://127.0.0.1:18810",
                    "Double-click must select and commit immediately");
            }
            finally
            {
                if (picker.Window.IsVisible) picker.Window.Close();
            }
        }

        // 3. QuickControlWindow: scanning/reading must NOT disable instance selector; only active instance switch/routeBusy disables it
        {
            var device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            QuickControlWindow? panel = null;
            try
            {
                device.Show();
                panel = new QuickControlWindow(device);
                var instanceBox = Field<ComboBox>(panel, "_instance");
                var agentBox = Field<ComboBox>(panel, "_agent");
                var discovered = new[]
                {
                    new DiscoveredHashiInstance("HASHI1", "http://127.0.0.1:18800", HashiDiscoveryStatus.Ready, "WSL", "小夏", true, 1),
                    new DiscoveredHashiInstance("HASHI6", "http://127.0.0.1:18810", HashiDiscoveryStatus.Ready, "Windows", "诗涵", true, 1)
                };
                panel.SetDiscoveredInstances(discovered, hashiReachable: true);
                panel.Render(new HashiQuickSnapshot((JsonObject)Snapshot.DeepClone()),
                    HashiInstanceBindingSnapshot.Create("HASHI1", "http://127.0.0.1:18800"),
                    companionVisible: true, loading: true, routeBusy: false, notice: "Scanning...", error: false, instanceSwitching: false);
                Expect(instanceBox.IsEnabled, "Scanning or reading controls must NOT disable HASHI instance switching");
                Expect(!agentBox.IsEnabled, "Controls read should still guard agent/model edits while loading");
                panel.Render(new HashiQuickSnapshot((JsonObject)Snapshot.DeepClone()),
                    HashiInstanceBindingSnapshot.Create("HASHI1", "http://127.0.0.1:18800"),
                    companionVisible: true, loading: true, routeBusy: false, notice: "", error: false, instanceSwitching: true);
                Expect(!instanceBox.IsEnabled, "Active instance switch commit must guard against duplicate submits");
            }
            finally
            {
                panel?.Close();
                device.Close();
            }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            ClientChecks().GetAwaiter().GetResult();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            DialogAndInstanceSelectorChecks();
            if (!args.Contains("--no-pointer")) WindowChecks();
            app.Shutdown();
            Console.WriteLine($"Quick controls: {_checks} checks passed."); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
