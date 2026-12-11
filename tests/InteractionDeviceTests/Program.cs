using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Hashiko.Presence;
using ShapePath = System.Windows.Shapes.Path;

internal static class Program
{
    private static int _assertions;
    private static T Field<T>(InteractionDevice device, string name) where T : class =>
        typeof(InteractionDevice).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(device) as T
        ?? throw new InvalidOperationException($"Missing {name}");
    private static void Expect(bool condition, string message)
    { _assertions++; if (!condition) throw new InvalidOperationException(message); }
    private static void Press(UIElement surface, bool down) => surface.RaiseEvent(new MouseButtonEventArgs(
        Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
    { RoutedEvent = down ? UIElement.PreviewMouseLeftButtonDownEvent : UIElement.PreviewMouseLeftButtonUpEvent, Source = surface });
    private static void Submit(InteractionDevice device) =>
        typeof(InteractionDevice).GetMethod("SubmitText", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(device, null);
    private static void Until(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => { if (done() || clock.ElapsedMilliseconds > 3000) frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        Expect(done(), "native async input did not settle");
    }

    private sealed class ScriptedTouch(int id, FrameworkElement surface) : TouchDevice(id), IDisposable
    {
        private TouchAction _action;
        public void Down()
        {
            SetActiveSource(PresentationSource.FromVisual(surface)!);
            Activate(); _action = TouchAction.Down; ReportDown();
        }
        public void Up() { _action = TouchAction.Up; ReportUp(); Deactivate(); }
        public override TouchPoint GetTouchPoint(IInputElement? relativeTo)
        {
            var target = relativeTo as UIElement ?? (UIElement)PresentationSource.FromVisual(surface)!.RootVisual;
            var p = surface.TranslatePoint(new Point(surface.ActualWidth / 2, surface.ActualHeight / 2), target);
            return new TouchPoint(this, p, new Rect(p, new Size(1, 1)), _action);
        }
        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo) => new() { GetTouchPoint(relativeTo) };
        public void Dispose() { if (IsActive) { Capture(null); Deactivate(); } }
    }

    private static bool KeepWithPendingForTest(InteractionDevice device, SafeVoiceDraftScope scope, string transcript, string pendingId) =>
        device.KeepVoiceDraft(scope, transcript, pendingId);

    private static void PendingKeepChecks()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hap-pending-test-" + Guid.NewGuid().ToString("N"));
        var store = new SafeVoiceDraftStore(directory);
        var binding = HashiInstanceBindingSnapshot.Create("TEST", "http://127.0.0.1:18804");
        var original = new SafeVoiceDraftScope(binding, "pending-original", 1);
        var other = new SafeVoiceDraftScope(binding, "pending-other", 1);
        InteractionDevice? device = null;
        try
        {
            device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            device.ConfigureVoiceDraftStore(store); device.Show(); device.UpdateLayout();
            device.RestoreVoiceDraft(original);
            var input = Field<TextBox>(device, "_textBox");
            Expect(KeepWithPendingForTest(device, original, "same transcript", "pending-one") &&
                input.Text == "same transcript", "the first Keep must append once");
            input.Text += " edited";
            Expect(KeepWithPendingForTest(device, original, "same transcript", "pending-one") &&
                input.Text == "same transcript edited", "repeating one PendingId must not append or lose edits");
            device.Close(); device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            device.ConfigureVoiceDraftStore(store); device.Show(); device.UpdateLayout();
            device.RestoreVoiceDraft(original); input = Field<TextBox>(device, "_textBox");
            Expect(KeepWithPendingForTest(device, original, "same transcript", "pending-one") &&
                input.Text == "same transcript edited",
                "a retry after an unconfirmed server decision and reopen must preserve edits without duplication");
            Expect(KeepWithPendingForTest(device, original, "same transcript", "pending-two") &&
                input.Text == "same transcript edited\n\nsame transcript",
                "a different PendingId with identical text must append");
            device.RestoreVoiceDraft(other);
            Expect(KeepWithPendingForTest(device, other, "same transcript", "pending-one") &&
                input.Text == "same transcript", "pending identity must be scoped to the original conversation");
            device.RestoreVoiceDraft(original);
            Field<Button>(device, "_discardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(KeepWithPendingForTest(device, original, "same transcript", "pending-one") &&
                input.Text.Length == 0,
                "repeating an already handled PendingId must not recreate a discarded draft");
        }
        finally
        {
            device?.Close();
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
        }
    }

    private static void IsolateRestartTestData(string directory)
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, "app-data"));
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Hashiko.AppSettings).TypeHandle);
        foreach (var (property, value) in new[]
        {
            ("AppDataDir", System.IO.Path.Combine(root, "AgentPresence")),
            ("LegacyAppDataDir", System.IO.Path.Combine(root, "LegacyHashiko"))
        })
        {
            var field = typeof(Hashiko.AppSettings).GetField("<" + property + ">k__BackingField",
                BindingFlags.NonPublic | BindingFlags.Static) ?? throw new InvalidOperationException(property);
            var method = new System.Reflection.Emit.DynamicMethod("SetTest" + property, typeof(void),
                new[] { typeof(string) }, typeof(Hashiko.AppSettings), true);
            var il = method.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Stsfld, field);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            ((Action<string>)method.CreateDelegate(typeof(Action<string>)))(value);
        }
        if (!Hashiko.AppSettings.AppDataDir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Restart test data isolation failed");
    }

    private static int RestartInSeparateProcesses()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "hap-restart-test-" + Guid.NewGuid().ToString("N"));
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("process executable unavailable");
        var assembly = Assembly.GetExecutingAssembly().Location;
        try
        {
            foreach (var phase in new[] { "save", "restore" })
            {
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(executable), "dotnet",
                    StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(assembly);
                start.ArgumentList.Add("--safe-voice-restart-" + phase);
                start.ArgumentList.Add(directory);
                using var child = Process.Start(start) ?? throw new InvalidOperationException("restart test did not start");
                if (!child.WaitForExit(30000))
                {
                    child.Kill(entireProcessTree: true); child.WaitForExit();
                    throw new InvalidOperationException("restart test timed out: " + phase);
                }
                Console.Write(child.StandardOutput.ReadToEnd());
                Console.Error.Write(child.StandardError.ReadToEnd());
                if (child.ExitCode != 0) throw new InvalidOperationException("restart test failed: " + phase);
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("Separate-process Safe Voice: FAIL: " + ex); return 1; }
        finally { if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true); }
    }

    private static int RestartAfterCleanupFailureChecks(string phase, string directory)
    {
        Hashiko.Loc.Initialize("en");
        var store = new SafeVoiceDraftStore(directory);
        var binding = HashiInstanceBindingSnapshot.Create("TEST", "http://127.0.0.1:18804");
        var scope = new SafeVoiceDraftScope(binding, "restart-locked-cleanup", 1);
        var device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
        System.IO.FileStream? locked = null;
        try
        {
            device.ConfigureVoiceDraftStore(store); device.Show(); device.UpdateLayout();
            var input = Field<TextBox>(device, "_textBox");
            var send = Field<Button>(device, "_sendButton");
            if (phase == "save")
            {
                Expect(store.Load(scope) == null, "isolated restart test must start without a draft");
                device.RestoreVoiceDraft(scope);
                Expect(device.KeepVoiceDraft(scope, "already accepted", "restart-pending"),
                    "create the test draft with its pending identity");
                var draftFile = System.IO.Directory.GetFiles(directory, "*.json").Single();
                var sends = 0;
                device.TextSender = (value, id) =>
                {
                    sends++;
                    locked = new System.IO.FileStream(draftFile, System.IO.FileMode.Open,
                        System.IO.FileAccess.Read, System.IO.FileShare.None);
                    return Task.FromResult(true);
                };
                Submit(device);
                Expect(sends == 1 && input.Text.Length == 0,
                    "HASHI-confirmed send must succeed when local cleanup is locked");
                locked?.Dispose(); locked = null;
                var retained = store.Load(scope);
                Expect(retained?.InteractionId.Length > 0 && retained.Snapshot == "already accepted",
                    "the failed cleanup must retain the original submission identity");
            }
            else
            {
                var before = store.Load(scope);
                Expect(before?.InteractionId.Length > 0, "the previous process must leave its original identity");
                var sends = 0; var retriedId = "";
                device.TextSender = (value, id) => { sends++; retriedId = id; return Task.FromResult(false); };
                device.RestoreVoiceDraft(scope);
                Expect(input.Text == "already accepted" && sends == 0,
                    "restart must retain the text without automatically sending");
                Expect((string)send.Content == "Retry send" &&
                    Field<TextBox>(device, "_statusBox").Text ==
                        "The previous send may have reached HASHI. Check the conversation before retrying; the same submission ID will be used.",
                    "a previously submitted draft must be visibly identified as a possibly sent retry");
                Expect(device.KeepVoiceDraft(scope, "already accepted", "restart-pending") &&
                    input.Text == "already accepted" &&
                    Field<TextBox>(device, "_statusBox").Text == Hashiko.Loc.T("device.voice_confirmation.previous_send_unknown"),
                    "an unconfirmed Keep retry after process restart must preserve the text and send warning");
                input.Text += " edited";
                Expect((string)send.Content == Hashiko.Loc.T("device.send") && sends == 0,
                    "editing into a new message must not automatically send");
                input.Text = "already accepted";
                Expect((string)send.Content == Hashiko.Loc.T("device.voice_confirmation.retry_send") &&
                    Field<TextBox>(device, "_statusBox").Text == Hashiko.Loc.T("device.voice_confirmation.previous_send_unknown"),
                    "returning to the prior submission must restore the retry warning");
                Submit(device);
                Expect(sends == 1 && retriedId == before!.InteractionId,
                    "an explicit retry must preserve the original InteractionId");
            }
            Console.WriteLine($"CROSS-PROCESS {phase}: PASS, pid={Environment.ProcessId}, checks={_assertions}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine($"CROSS-PROCESS {phase}: FAIL: {ex}"); return 1; }
        finally { locked?.Dispose(); device.Close(); }
    }

    private static int SafeVoiceDraftChecks()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hap-draft-test-" + Guid.NewGuid().ToString("N"));
        var store = new SafeVoiceDraftStore(directory);
        var binding = HashiInstanceBindingSnapshot.Create("TEST", "http://127.0.0.1:18804");
        var first = new SafeVoiceDraftScope(binding, "session-one", 1);
        var second = new SafeVoiceDraftScope(binding, "session-two", 1);
        InteractionDevice? device = null;
        InteractionDevice? restored = null;
        try
        {
            PendingKeepChecks();
            device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            device.ConfigureVoiceDraftStore(store);
            device.Show(); device.UpdateLayout();
            var input = Field<TextBox>(device, "_textBox");
            device.RestoreVoiceDraft(first); // Freeze the existing input's known destination.
            input.Text = "existing draft";
            var sends = 0;
            var originalId = "";
            device.TextSender = (value, id) => { sends++; originalId = id; return Task.FromResult(false); };
            var dialogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            dialogTimer.Tick += (_, _) =>
            {
                var dialog = device.OwnedWindows.OfType<SafeVoiceConfirmWindow>().FirstOrDefault();
                if (dialog == null) return;
                dialogTimer.Stop();
                var keep = (Button)typeof(SafeVoiceConfirmWindow)
                    .GetField("_keepButton", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            dialogTimer.Start();
            var choice = device.ConfirmVoiceTranscript("中文转写", () => device.KeepVoiceDraft(first, "中文转写"));
            dialogTimer.Stop();
            Expect(choice == SafeVoiceChoice.Keep, "keep should finish the real confirmation dialog");
            Until(() => input.IsKeyboardFocused);
            Expect(Field<Grid>(device, "_textPanel").Visibility == Visibility.Visible,
                "keep must leave the editor open for continued typing");
            Expect(input.Text == "existing draft\n\n中文转写" && sends == 0,
                "keep must preserve existing input and never send");
            input.Text += " edited";
            var currentText = input.Text;
            store.Save(new SafeVoiceDraft(first, "older saved copy"));
            Expect(device.KeepVoiceDraft(first, "second transcript") &&
                input.Text == currentText + "\n\nsecond transcript",
                "a stale stored copy must not be duplicated into the current draft");
            var editClock = Stopwatch.StartNew();
            for (var i = 0; i < 40; i++) input.Text += "x";
            editClock.Stop();
            Expect(store.Load(first)?.Text == input.Text, "edits must persist");
            Console.WriteLine($"40 draft edits and saves: {editClock.Elapsed.TotalMilliseconds:F1} ms");
            var beforePerformance = input.Text;
            var editTimes = new double[120];
            for (var i = 0; i < editTimes.Length; i++)
            {
                var tick = Stopwatch.StartNew();
                input.AppendText(i % 2 == 0 ? "汉" : "a");
                editTimes[i] = tick.Elapsed.TotalMilliseconds;
            }
            Array.Sort(editTimes);
            input.Select(input.Text.Length, 0);
            var pasteClock = Stopwatch.StartNew();
            input.SelectedText = new string('稿', 12000);
            pasteClock.Stop();
            Expect(store.Load(first)?.Text == input.Text, "large text insertion must persist");
            Console.WriteLine($"120 rapid CJK/Latin edits: p50 {editTimes[60]:F2} ms, p95 {editTimes[114]:F2} ms, max {editTimes[^1]:F2} ms; 12000-character insertion: {pasteClock.Elapsed.TotalMilliseconds:F2} ms");
            input.Text = beforePerformance;
            Submit(device);
            Expect(sends == 1 && originalId.Length > 0 && input.Text.Length > 0,
                "an unconfirmed send must preserve the draft");
            device.RestoreVoiceDraft(second);
            Expect(input.Text.Length == 0 && store.Load(first)?.Text.Contains("edited") == true,
                "switching sessions must preserve and hide the original draft");
            Expect(device.KeepVoiceDraft(second, "second session"), "second session must keep its own draft");
            Expect(store.Load(first)?.Text.Contains("中文转写") == true &&
                store.Load(second)?.Text == "second session", "different sessions must stay isolated");
            Field<Button>(device, "_discardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(input.Text.Length == 0 && store.Load(second)?.Text == "" &&
                store.Load(first)?.Text.Contains("中文转写") == true && sends == 1,
                "explicit discard must clear only this draft without sending");
            device.Close(); device = null;

            restored = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            restored.ConfigureVoiceDraftStore(store);
            restored.Show(); restored.UpdateLayout();
            var recovered = Field<TextBox>(restored, "_textBox");
            var savedDrafts = Field<Button>(restored, "_savedDraftsButton");
            savedDrafts.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var original = savedDrafts.ContextMenu!.Items.OfType<MenuItem>()
                .Single(item => item.Tag is SafeVoiceDraftScope scope && scope == first);
            original.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Expect(recovered.Text.Contains("中文转写") && recovered.Text.Contains("edited"),
                "saved drafts must be selectable and editable without querying HASHI");
            savedDrafts.ContextMenu.IsOpen = false;
            Expect(recovered.Text.Contains("中文转写") && recovered.Text.Contains("edited"),
                "restart must restore the original conversation's edited draft");
            var retryId = "";
            restored.TextSender = (value, id) => { retryId = id; return Task.FromResult(true); };
            Submit(restored);
            Expect(retryId == originalId, "retry after restart must preserve the request identity");
            Expect(recovered.Text.Length == 0 && store.Load(first)?.Text == "",
                "only an accepted send clears the stored draft");

            recovered.Text = "unscoped existing input";
            Expect(restored.KeepVoiceDraft(second, "separate transcript") &&
                restored.LastKeptDraftSeparate && recovered.Text == "unscoped existing input" &&
                store.Load(second)?.Text == "separate transcript",
                "input with unknown destination must remain separate from the voice draft");
            recovered.Clear();
            restored.RestoreVoiceDraft(second);
            Expect(recovered.Text == "separate transcript",
                "the separately kept draft must be recoverable after existing input is handled");
            recovered.Text += " 离线编辑";
            Expect(store.Load(second)?.Text == recovered.Text,
                "an offline edit must persist in its original session");
            store.Save(new SafeVoiceDraft(first, "target draft"));
            var useCurrentRequests = 0;
            restored.UseCurrentSessionRequested += () => useCurrentRequests++;
            savedDrafts.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var useCurrent = savedDrafts.ContextMenu!.Items.OfType<MenuItem>()
                .Single(item => item.Tag == null && item.IsEnabled);
            useCurrent.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            savedDrafts.ContextMenu.IsOpen = false;
            Expect(useCurrentRequests == 1 && restored.ActiveVoiceDraftScope == second,
                "choosing a target must not silently change the original session or send");
            Expect(restored.CopyVoiceDraftTo(first) && restored.ActiveVoiceDraftScope == first &&
                recovered.Text == "target draft\n\nseparate transcript 离线编辑" &&
                store.Load(second)?.Text == "separate transcript 离线编辑" &&
                store.Load(first)?.Text == recovered.Text,
                "an explicitly chosen session keeps the original and existing target drafts");
            Field<Button>(restored, "_discardDraftButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // A confirmed send stays confirmed even if this exact local file cannot be cleared.
            store.Save(new SafeVoiceDraft(first, "other session remains"));
            Expect(restored.KeepVoiceDraft(second, "already delivered"), "save the draft to be sent");
            var secondFile = System.IO.Directory.GetFiles(directory, "*.json")
                .Single(path => System.IO.File.ReadAllText(path).Contains("session-two"));
            System.IO.FileStream? lockedDraft = null;
            var confirmedSends = 0;
            restored.TextSender = (value, id) =>
            {
                confirmedSends++;
                lockedDraft = new System.IO.FileStream(secondFile, System.IO.FileMode.Open,
                    System.IO.FileAccess.Read, System.IO.FileShare.None);
                return Task.FromResult(true);
            };
            try
            {
                Submit(restored);
                Expect(confirmedSends == 1 && recovered.Text.Length == 0,
                    "accepted text must leave the editor even if local draft cleanup fails");
            }
            finally { lockedDraft?.Dispose(); }
            Expect(store.Load(first)?.Text == "other session remains", "cleanup must not affect another draft");
            restored.RestoreVoiceDraft(second);
            Expect(!Field<Button>(restored, "_sendButton").IsEnabled,
                "an uncleared accepted draft must not be offered for the same send again");
            Submit(restored);
            Expect(confirmedSends == 1, "accepted text must not be submitted again");
            recovered.Text += " edited into a new message";
            Expect(Field<Button>(restored, "_sendButton").IsEnabled,
                "a deliberate edit must allow a new message");

            var badDirectory = System.IO.Path.Combine(directory, "not-a-directory");
            System.IO.File.WriteAllText(badDirectory, "existing file");
            restored.ConfigureVoiceDraftStore(new SafeVoiceDraftStore(badDirectory));
            recovered.Text = "existing input";
            Expect(!restored.KeepVoiceDraft(first, "unsaved transcript") && recovered.Text == "existing input",
                "a failed write must not overwrite existing input or claim the transcript was saved");

            var corruptDirectory = System.IO.Path.Combine(directory, "corrupt");
            var corruptStore = new SafeVoiceDraftStore(corruptDirectory);
            corruptStore.Save(new SafeVoiceDraft(first, "original"));
            corruptStore.Save(new SafeVoiceDraft(second, "another readable draft"));
            var savedFile = System.IO.Directory.GetFiles(corruptDirectory, "*.json")
                .Single(path => System.IO.File.ReadAllText(path).Contains("session-one"));
            System.IO.File.WriteAllText(savedFile, "{corrupt");
            var readableDrafts = corruptStore.List(out var hasUnreadable);
            Expect(hasUnreadable && readableDrafts.Count == 1 && readableDrafts[0].Scope == second,
                "an unreadable draft must be reported without hiding other local drafts");
            var refused = false;
            try { corruptStore.Save(new SafeVoiceDraft(first, "replacement")); }
            catch (Exception) { refused = true; }
            Expect(refused && System.IO.File.ReadAllText(savedFile) == "{corrupt",
                "an unreadable draft must not be overwritten");
            Console.WriteLine($"Safe Voice draft: {_assertions} checks passed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine($"Safe Voice draft: FAIL: {ex}"); return 1; }
        finally
        {
            device?.Close(); restored?.Close();
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] is "--safe-voice-restart-save" or "--safe-voice-restart-restore")
        {
            IsolateRestartTestData(args[1]);
            return RestartAfterCleanupFailureChecks(args[0].EndsWith("save") ? "save" : "restore", args[1]);
        }
        if (args.Contains("--safe-voice"))
        {
            var result = SafeVoiceDraftChecks();
            return result == 0 ? RestartInSeparateProcesses() : result;
        }
        if (args.Contains("--native-voice")) return NativeVoicePlayback.Run();
        if (args.Contains("--ui-layout")) return DevicePresentationChecks.Run(args);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        InteractionDevice? device = null;
        try
        {
            var construction = Stopwatch.StartNew();
            device = new InteractionDevice { Left = -10000, Top = -10000, ShowActivated = false };
            device.Show(); device.UpdateLayout();
            var visibleMs = construction.Elapsed.TotalMilliseconds;
            var face = Field<Ellipse>(device, "_pttFace");
            var glyph = Field<ShapePath>(device, "_pttGlyph");
            var surface = (FrameworkElement)VisualTreeHelper.GetParent(face);
            Expect(ReferenceEquals(surface, VisualTreeHelper.GetParent(glyph)), "visible icon and hold surface must share hit testing");
            var center = face.TranslatePoint(new Point(face.ActualWidth / 2, face.ActualHeight / 2), surface);
            var hit = surface.InputHitTest(center) as UIElement;
            Expect(hit != null, "visible microphone center must accept input");
            var started = 0; var stopped = 0; var cancelled = 0;
            device.PttStarted += () => started++;
            device.PttStopped += () => stopped++;
            device.PttCancelled += () => cancelled++;
            var callback = Stopwatch.StartNew();
            Press(hit!, true); var pressMs = callback.Elapsed.TotalMilliseconds;
            Press(hit!, false);
            Expect(started == 1 && stopped == 1 && cancelled == 0, $"one deliberate hold must send once (start={started}, stop={stopped}, cancel={cancelled}, visible={surface.IsVisible})");
            Press(hit!, false);
            Expect(stopped == 1, "duplicate release must not resend");
            Press(hit!, true);
            surface.ReleaseMouseCapture();
            Expect(started == 2 && stopped == 1 && cancelled == 1, "native capture loss must cancel without sending");
            Press(hit!, false);
            Expect(stopped == 1 && cancelled == 1, "late release after loss must not send or cancel again");
            device.Hide();
            Press(hit!, true);
            Expect(started == 2, "failed native capture must never start microphone work");
            device.Show(); device.UpdateLayout();

            // Real WPF TouchDevice routing and capture, without claiming a physical digitiser.
            using var finger = new ScriptedTouch(9101, surface);
            using var secondFinger = new ScriptedTouch(9102, surface);
            var beforeTouchStart = started; var beforeTouchStop = stopped;
            finger.Down();
            Expect(started == beforeTouchStart + 1 && ReferenceEquals(finger.Captured, surface),
                "WPF touch must own capture and start exactly once");
            secondFinger.Down(); secondFinger.Up();
            Expect(started == beforeTouchStart + 1 && stopped == beforeTouchStop,
                "second WPF finger or promoted mouse must not start/commit another hold");
            finger.Up();
            Expect(stopped == beforeTouchStop + 1, "matching WPF touch release must commit once");
            using var cancelledFinger = new ScriptedTouch(9103, surface);
            cancelledFinger.Down();
            device.CancelPttGesture();
            Expect(cancelledFinger.Captured == null, "cancel must release real WPF touch capture");
            cancelledFinger.Up();
            Expect(stopped == beforeTouchStop + 1, "late WPF touch release after cancel must not submit");
            var beforeCallStart = started;

            var gesture = new HoldGesture();
            var acquired = 0;
            Expect(gesture.Begin("touch", 41, () => { acquired++; return true; }), "touch must acquire one hold");
            Expect(!gesture.Begin("mouse", 0, () => { acquired++; return true; }) && acquired == 1,
                "promoted mouse must not acquire or start a second hold");
            Expect(!gesture.Commit("touch", 42), "a second finger must not release the first");
            Expect(gesture.Cancel() && !gesture.Commit("touch", 41) && !gesture.Cancel(), "cancel must fence stale and duplicate completion");
            Expect(!gesture.Begin("pen", 7, () => false) && !gesture.Active, "failed capture must leave pen input idle");
            Expect(gesture.Begin("pen", 7, () => true) && gesture.Commit("pen", 7), "pen must retain its own supported path");

            var hangups = 0;
            device.HangupRequested += () => hangups++;
            device.SetInCall(true);
            Press(hit!, true); Press(hit!, false);
            Expect(started == beforeCallStart && hangups == 0, "call indicator must neither record nor hang up");
            Field<Button>(device, "_hangupButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(hangups == 1, "dedicated hangup must request one end");
            device.SetInCall(false);
            device.SetDesktopPending(true);
            Press(hit!, true); Press(hit!, false);
            Expect(started == beforeCallStart, "pending desktop dial must not admit a second microphone owner");
            device.SetDesktopPending(false);
            device.SetDesktopInCall(true); device.SetInCall(false);
            Press(hit!, true); Press(hit!, false);
            Expect(started == beforeCallStart, "legacy presentation completion must not clear actual desktop media occupancy");
            device.SetDesktopInCall(false);
            var media = new DesktopMedia("HASHI6", "hashiko", "primary", 1, "phone-one", "phone", "connecting", true, false);
            var callLabel = Field<TextBlock>(device, "_pttLabel");
            var muteButton = Field<Button>(device, "_muteButton");
            device.SetDesktopMedia(media);
            Expect(callLabel.Text.Contains(Hashiko.Loc.T("device.phone")) && !callLabel.Text.Contains("00:"),
                "connecting receipt must show transport without fabricating connected time");
            device.SetDesktopMedia(media with { Phase = "active" });
            Expect(callLabel.Text.Contains(Hashiko.Loc.T("device.call_connected")) && muteButton.IsVisible && muteButton.IsEnabled,
                "real active receipt must expose connected state and direct microphone control");
            var callActions = new List<string>(); device.DesktopActionRequested += callActions.Add;
            device.SetDesktopAvailable(true); muteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(callActions.SequenceEqual(new[] { "toggle_mute" }), "native mute must reach existing desktop owner exactly once");
            device.SetDesktopMedia(media with { Phase = "active", Muted = true });
            Expect(callLabel.Text.Contains(Hashiko.Loc.T("device.call_muted")) && (string)muteButton.Content == Hashiko.Loc.T("device.unmute"),
                "mute presentation must follow actual media telemetry");
            Thread.Sleep(1100); device.SetDesktopMedia(media with { Phase = "active" }, false);
            Expect(callLabel.Text.Contains(Hashiko.Loc.T("device.call_unknown")) && !muteButton.IsEnabled && callLabel.Text.Contains("00:01"),
                "lost telemetry must preserve scoped occupancy and elapsed time while disabling unconfirmed control");
            device.SetDesktopMedia(media with { CallId = "video-two", Transport = "call", Phase = "listening" });
            Expect(callLabel.Text.Contains(Hashiko.Loc.T("device.video")) && callLabel.Text.Contains("00:00"),
                "new call identity must reset its own clock and expose actual mode");
            device.SetDesktopMedia(null); device.SetDesktopAvailable(false);
            Expect(muteButton.Visibility == Visibility.Collapsed && callLabel.Text.Length == 0 &&
                System.Windows.Automation.AutomationProperties.GetName(surface) == Hashiko.Loc.T("device.hold"),
                "confirmed end must restore native input and retire call-only controls");
            var recoveredStarts = started; var recoveredStops = stopped;
            Press(hit!, true); Press(hit!, false);
            Expect(started == recoveredStarts + 1 && stopped == recoveredStops + 1,
                "confirmed call end must actually restore a single PTT capture and commit");
            beforeCallStart = started;
            device.DesktopActionRequested -= callActions.Add;
            device.SetExternalMediaBusy(true);
            Press(hit!, true); Press(hit!, false);
            Expect(started == beforeCallStart && Field<Button>(device, "_hangupButton").Visibility == Visibility.Collapsed,
                "foreign media must block microphone capture without offering another call's hangup");
            device.SetExternalMediaBusy(false);
            var voiceStops = 0; device.VoiceStopRequested += () => voiceStops++;
            var voiceStop = Field<Button>(device, "_stopVoice");
            Expect(voiceStop.Visibility == Visibility.Collapsed, "idle must not show a voice stop");
            var width = device.ActualWidth; var height = device.ActualHeight;
            device.SetVoicePlayback(true); device.UpdateLayout();
            Expect(voiceStop.IsVisible && voiceStop.IsEnabled, "playing reply must expose speech stop");
            Expect(device.ActualWidth == width && device.ActualHeight == height, "playback must keep the device stable");
            voiceStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(voiceStops == 1, "speech stop must forward once");
            device.SetInCall(true);
            Expect(voiceStop.Visibility == Visibility.Collapsed, "call media must keep ownership of its output");
            device.SetInCall(false); device.SetVoicePlayback(false);
            voiceStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(voiceStops == 1, "hidden stale speech-stop clicks must do nothing");

            var text = Field<TextBox>(device, "_textBox"); var send = Field<Button>(device, "_sendButton");
            text.Text = "尚未确认的草稿";
            Submit(device);
            Expect(text.Text.Length > 0, "unavailable sender must preserve the draft");
            var pending = new TaskCompletionSource<bool>();
            var submissions = 0; var firstId = ""; var retryId = "";
            device.TextSender = (value, id) => { submissions++; firstId = id; return pending.Task; };
            Submit(device); Submit(device);
            Expect(submissions == 1 && !send.IsEnabled && text.IsReadOnly && text.Text.Length > 0,
                "pending send must preserve the draft and block double activation");
            pending.SetResult(false); Until(() => send.IsEnabled);
            Expect(text.Text == "尚未确认的草稿", "rejected/unconfirmed send must preserve original input");
            device.TextSender = (value, id) => { retryId = id; return Task.FromResult(true); };
            Submit(device);
            Expect(firstId == retryId && firstId.Length > 0, "explicit retry must reuse the same idempotency identity");
            Expect(text.Text.Length == 0, "only accepted delivery may clear the draft");

            var touchButton = Field<Button>(device, "_phoneButton");
            foreach (var name in new[] { "_phoneButton", "_videoButton" })
            {
                var button = Field<Button>(device, name);
                device.SetLayoutPreferences("touch", 1, 100); device.UpdateLayout();
                var bounds100 = button.TransformToAncestor(device).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                Expect(bounds100.Width >= 48 && bounds100.Height >= 48,
                    $"touch 100% {name} actual hit region must be at least 48 DIP, got {bounds100.Width}x{bounds100.Height}");
                Console.WriteLine($"Touch target at 100%: {name}={bounds100.Width}x{bounds100.Height} DIP");
                device.SetLayoutPreferences("touch", 1, 50); device.UpdateLayout();
                var bounds50 = button.TransformToAncestor(device).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                Expect(Math.Abs(bounds50.Width - bounds100.Width / 2) < 1 &&
                    Math.Abs(bounds50.Height - bounds100.Height / 2) < 1,
                    "touch density must compose with the user's size preference");
            }
            device.SetLayoutPreferences("compact", 1.25, 200); device.UpdateLayout();
            var scaledBounds = touchButton.TransformToAncestor(device).TransformBounds(new Rect(0, 0, touchButton.ActualWidth, touchButton.ActualHeight));
            Expect(scaledBounds.Width >= 55, "larger text preference must grow device space rather than clip its controls");
            device.SetLayoutPreferences("compact", 1); device.UpdateLayout();
            var localCancel = 0; device.CancelDesktopLaunchRequested += () => localCancel++;
            device.SetDesktopPending(true); device.SetDesktopCanCancel(true);
            Field<Button>(device, "_hangupButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(localCancel == 1 && Field<Button>(device, "_hangupButton").IsVisible, "unclaimed launch has a dedicated cancel action");
            device.SetDesktopCanCancel(false); device.SetDesktopPending(false);
            var phone = Field<Button>(device, "_phoneButton"); var video = Field<Button>(device, "_videoButton");
            Expect(!phone.IsEnabled && !video.IsEnabled, "unconnected bridge must not advertise working call buttons");
            var actions = new List<string>(); device.DesktopActionRequested += actions.Add;
            device.SetDesktopAvailable(true);
            phone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            video.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Expect(actions.SequenceEqual(new[] { "start_phone", "start_call" }), "the two native buttons must retain distinct actions");
            device.SetDesktopAvailable(false);
            device.SetCompanionVisible(false);
            Expect(Field<Button>(device, "_hideCompanion").Content is ShapePath, "visibility must retain the vector icon system");
            device.SetCompanionVisible(true);
            Hashiko.Loc.Initialize("zh"); device.ApplyLanguage();
            device.SetRouteLabel("HASHI6"); device.SetConnectionState("测试界面 · 未发起通话", false); device.UpdateLayout();
            Expect(Field<TextBlock>(device, "_pttLabel").Text.Length == 0 &&
                System.Windows.Automation.AutomationProperties.GetName(surface) == Hashiko.Loc.T("device.hold"),
                "language change keeps the icon-only hold action accessible");

            var outputIndex = Array.IndexOf(args, "--render");
            if (outputIndex >= 0 && outputIndex + 1 < args.Length)
            {
                var file = System.IO.Path.GetFullPath(args[outputIndex + 1]);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(device.ActualWidth * 2),
                    (int)Math.Ceiling(device.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(device);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = System.IO.File.Create(file); encoder.Save(stream);
            }
            Console.WriteLine($"PASS: {_assertions} native UI/hold/draft assertions; visible_layout_ms={visibleMs:F2}; press_callback_ms={pressMs:F3}");
            Console.WriteLine("Touch/pen ownership is component-tested; physical touchscreen and microphone acceptance are separate.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine($"Interaction device tests: FAIL: {ex}"); return 1; }
        finally { device?.Close(); }
    }
}
