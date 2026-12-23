using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DisplayWeave
{
    // Windows moved from outside, with nothing loaded into the app: maximized and borderless fullscreen windows,
    // and windows shown without their title bar under a Borderless in region rule.
    public sealed partial class FullscreenController
    {
        // Windows fitted from outside, pinned to their process identity for restoration.
        private sealed class MaximizedFit
        {
            internal ApplicationIdentity Target;
            internal int Attempts;
            internal DateTime LastAttempt;
            internal Rectangle Region;
            // Why the component is not used, kept after a successful fit clears the failure.
            internal string Reason;
            // A Borderless in region rule removed these styles; they and the window's first place return on release.
            internal bool Styled;
            internal long RemovedStyle, RemovedExStyle;
            internal Rectangle OriginalBounds;
            // Clip-host experiment (FullscreenController.ClipHost.cs): the region-sized window the app is reparented into,
            // and the app's own top-level style to put back. OriginalBounds holds its place for the restore.
            internal IntPtr Host;
            internal long HostStyle, HostExStyle;
        }
        private readonly Dictionary<IntPtr, MaximizedFit> maximized = new Dictionary<IntPtr, MaximizedFit>();

        private const int MaximumFitAttempts = 4;
        // Maximized while Shift was held: left filling the monitor until restored.
        private readonly HashSet<string> shiftSkipped = new HashSet<string>(StringComparer.Ordinal);
        // Self-tests replace it; otherwise whether Shift is down right now.
        internal Func<bool> ShiftHeld = delegate { return (GetAsyncKeyState(0x10) & 0x8000) != 0; };
        // A borderless game that resized itself back, with the region it was in: a Borderless in region rule would fit it.
        private HandledApp suggestion;
        // A game can take a second to rebuild its swap chain before it handles the move.
        private static readonly TimeSpan FitRetryDelay = TimeSpan.FromSeconds(2);

        // Before an update: forget the windows fitted from outside instead of returning them to their whole monitor.
        // The next version adopts the maximized ones where they are, so they do not flash across the display; a borderless
        // fullscreen window stays in its region and is taken over when it next enters fullscreen. A window shown without
        // its title bar gets it back on exit as usual: the next version could not know its original style.
        // The app and region for a one-click Borderless in region rule, once; null when there is none.
        public HandledApp TakeSuggestion()
        {
            HandledApp result = suggestion;
            suggestion = null;
            return result;
        }

        public void LeaveFittedWindows()
        {
            // A clip-host window cannot be left for the next version: the host dies with this process, so release it first.
            foreach (IntPtr handle in new List<IntPtr>(maximized.Keys))
                if (!maximized[handle].Styled) { ReleaseHost(maximized[handle]); maximized.Remove(handle); }
        }

        // Chromium puts its fullscreen window back over the whole monitor whenever it is clicked, restacked or loses or
        // regains focus (its taskbar workaround). Called as soon as a top-level window moves: a fitted one goes straight back
        // to its region, without the window list a tick reads. True asks for a tick at once: a Chromium window just entered
        // fullscreen and needs its region, or a fitted one closed, changed process or was released.
        public bool RefitNow(IntPtr handle)
        {
            MaximizedFit fit;
            if (!maximized.TryGetValue(handle, out fit)) return !Paused && EnteredChromiumFullscreen(handle);
            if (fit.Styled || fit.Attempts >= MaximumFitAttempts || !ChromiumWindowProtection.IsChromiumWindow(fit.Target.WindowClass)) return false;
            uint pid;
            if (Paused || released.Contains(fit.Target.ProcessKey) || faulted.Contains(fit.Target.Key) || !IsWindow(handle) ||
                GetWindowThreadProcessId(handle, out pid) == 0 || pid != fit.Target.ProcessId) return true;
            try { FitMaximized(fit.Target, fit.Region); }
            catch (Exception ex) { Quarantine(fit.Target, ex); } // as in a tick: only this app is left alone
            return false;
        }

        // Cheap enough for every move of every window: the class first, then the style and size.
        private static bool EnteredChromiumFullscreen(IntPtr handle)
        {
            StringBuilder name = new StringBuilder(32);
            GetClassName(handle, name, name.Capacity);
            NativeRect bounds;
            return ChromiumWindowProtection.IsChromiumWindow(name.ToString()) && IsWindowVisible(handle) && !IsIconic(handle) &&
                GetWindowRect(handle, out bounds) && BorderlessFullscreen(handle, Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), null);
        }

        internal void FitMaximized(ApplicationIdentity target, Rectangle region)
        {
            IntPtr handle = target.Handle;
            MaximizedFit fit;
            maximized.TryGetValue(handle, out fit);
            if (fit != null && fit.Target.Key != target.Key) { ReleaseHost(fit); maximized.Remove(handle); fit = null; }
            Rectangle current, wanted, frame;
            if (!TryMaximizedBounds(handle, region, out current, out wanted, out frame)) return;
            // A restored window is back where Windows keeps its normal position; nothing to undo.
            if (IsIconic(handle) || !(IsZoomed(handle) || BorderlessFullscreen(handle, frame, fit)))
            {
                if (!IsIconic(handle)) shiftSkipped.Remove(target.Key);
                if (fit == null || IsIconic(handle)) return;
                ReleaseHost(fit); // left fullscreen: give the app back its own top-level window before forgetting it
                maximized.Remove(handle);
                // Restoring is the retry for a failed fit: show the component's reason again, not the old fit failure.
                if (fit.Attempts >= MaximumFitAttempts)
                {
                    if (String.IsNullOrEmpty(fit.Reason)) failureHistory.ClearTarget(target); else failureHistory.Record(target, fit.Reason);
                }
                return;
            }
            if (shiftSkipped.Contains(target.Key)) return;
            if (current == wanted)
            {
                // Already in its region, as the previous version leaves it during an update: adopt it, so exiting returns it.
                if (fit == null) maximized.Add(handle, new MaximizedFit { Target = target, Region = region,
                    Reason = OutsideOnlyReason(target.WindowClass) ?? failureHistory.For(target) });
                else if (fit.Attempts != 0) { fit.Attempts = 0; failureHistory.ClearTarget(target); }
                return;
            }
            if (fit == null && ShiftHeld())
            {
                shiftSkipped.Add(target.Key);
                LastMessage = "Left the " + Path.GetFileName(target.ExecutablePath) + " window filling its monitor because Shift was held. Restore and maximize it again to fit it.";
                return;
            }
            if (fit == null) maximized.Add(handle, fit = new MaximizedFit { Target = target,
                Reason = OutsideOnlyReason(target.WindowClass) ?? failureHistory.For(target) });
            fit.Region = region;
            // Chromium's resizing back is not a swap chain being rebuilt: no wait, and only a fight that never lets it
            // settle in its region (four moves without one tick seeing it fitted) stops the fit.
            bool chromium = ChromiumWindowProtection.IsChromiumWindow(target.WindowClass);
            // Experiment: clip the window inside a host we own instead of chasing its moves. Chromium cannot spread past the host.
            if (ClipHost && chromium) { FitHosted(handle, fit, region); return; }
            if (fit.Attempts >= MaximumFitAttempts || (!chromium && DateTime.UtcNow - fit.LastAttempt < FitRetryDelay)) return;
            fit.LastAttempt = DateTime.UtcNow;
            // A borderless game that resizes itself back once always will: each further move only risks crashing
            // an overlay that hooks its graphics.
            bool zoomed = IsZoomed(handle);
            if (++fit.Attempts >= (zoomed || chromium ? MaximumFitAttempts : 2))
            {
                fit.Attempts = MaximumFitAttempts;
                RecordFailure(target, zoomed ? "It keeps changing its maximized size, so DisplayWeave stopped fitting it. Restore and maximize it again to retry"
                    : chromium ? "It keeps resizing itself to fill its monitor, so DisplayWeave stopped fitting it. Leave fullscreen and enter it again to retry"
                    : "It resized itself back to fill its monitor, so DisplayWeave stopped moving it. Set it to Windowed and give it a Borderless in region rule on App rules", true);
                if (!zoomed && !chromium) suggestion = new HandledApp { Target = target, Region = region, State = HandledAppState.Error };
                return;
            }
            if (!SetWindowPos(handle, IntPtr.Zero, wanted.X, wanted.Y, wanted.Width, wanted.Height, FitFlags))
            {
                fit.Attempts = MaximumFitAttempts;
                RecordFailure(target, "Windows did not move " + Path.GetFileName(target.ExecutablePath) + " (Windows error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + "). An app running as administrator needs DisplayWeave restarted as administrator.");
                return;
            }
            LastMessage = "Fitted the " + Path.GetFileName(target.ExecutablePath) + " window into its region. Nothing is loaded into the app.";
        }

        // A Borderless in region rule: the window without its title bar and border, sized to its region, as a game
        // set to Windowed accepts. Nothing is loaded into the app. Minimized and maximized windows are left as they are.
        private void ShowBorderless(ApplicationIdentity target, Rectangle region)
        {
            IntPtr handle = target.Handle;
            readyApps.Add(new HandledApp { Target = target, Region = region, State = HandledAppState.Ready });
            MaximizedFit fit;
            maximized.TryGetValue(handle, out fit);
            if (fit != null && (fit.Target.Key != target.Key || !fit.Styled)) { ReleaseHost(fit); maximized.Remove(handle); fit = null; }
            NativeRect bounds;
            // Changing a style waits for the window's thread; a window that stopped responding would block this one.
            if (IsIconic(handle) || IsZoomed(handle) || IsHungAppWindow(handle) || !GetWindowRect(handle, out bounds)) return;
            Rectangle current = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            long style = WindowLong(handle, GwlStyle), extended = WindowLong(handle, GwlExStyle);
            // Some games put their title bar back and grow the window so the picture still fills the region, the title
            // bar above it (off screen for a region at the top of the display). That is fitted, not a fight over styles.
            if (((style & BorderStyles) == 0 && (extended & BorderExStyles) == 0 && current == region) || ClientBounds(handle) == region)
            {
                if (fit != null && fit.Attempts != 0 && fit.Attempts < MaximumFitAttempts) { fit.Attempts = 0; failureHistory.ClearTarget(target); }
                return;
            }
            if (fit == null) maximized.Add(handle, fit = new MaximizedFit { Target = target, Styled = true, OriginalBounds = current });
            fit.Region = region;
            if (fit.Attempts >= MaximumFitAttempts || DateTime.UtcNow - fit.LastAttempt < FitRetryDelay) return;
            fit.LastAttempt = DateTime.UtcNow;
            if (++fit.Attempts == MaximumFitAttempts)
            {
                RecordFailure(target, "It keeps putting back its title bar or size, so DisplayWeave stopped. Check that it is set to Windowed, then pause and resume handling to retry", true);
                return;
            }
            // Styles the app added back since its first fit return with it on release too.
            fit.RemovedStyle |= style & BorderStyles;
            fit.RemovedExStyle |= extended & BorderExStyles;
            SaveJournal(); // before the change, so a crash right after it can still be undone
            SetWindowLong(handle, GwlStyle, style & ~BorderStyles);
            SetWindowLong(handle, GwlExStyle, extended & ~BorderExStyles);
            if (!SetWindowPos(handle, IntPtr.Zero, region.X, region.Y, region.Width, region.Height, FitFlags | SwpFrameChanged))
            {
                fit.Attempts = MaximumFitAttempts;
                RecordFailure(target, "Windows did not move " + Path.GetFileName(target.ExecutablePath) + " (Windows error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + "). An app running as administrator needs DisplayWeave restarted as administrator.");
                return;
            }
            LastMessage = "Showed the " + Path.GetFileName(target.ExecutablePath) + " window without its title bar in its region. Nothing is loaded into the app.";
        }

        // The window's client area in screen coordinates, or empty when Windows does not report it.
        private static Rectangle ClientBounds(IntPtr handle)
        {
            NativeRect client;
            NativePoint origin = new NativePoint();
            if (!GetClientRect(handle, out client) || !ClientToScreen(handle, ref origin)) return Rectangle.Empty;
            return new Rectangle(origin.X, origin.Y, client.Right, client.Bottom);
        }

        // Gives a window shown borderless its title bar, border and first place back. A minimized or maximized
        // window keeps its place; only its frame returns. False while the window is not responding: the caller keeps
        // it, and the journal with it, and tries again.
        internal static bool RestoreBorderless(IntPtr handle, long removedStyle, long removedExStyle, Rectangle original)
        {
            if (IsHungAppWindow(handle)) return false;
            SetWindowLong(handle, GwlStyle, WindowLong(handle, GwlStyle) | removedStyle);
            SetWindowLong(handle, GwlExStyle, WindowLong(handle, GwlExStyle) | removedExStyle);
            uint flags = FitFlags | SwpFrameChanged | (IsIconic(handle) || IsZoomed(handle) ? SwpNoMove | SwpNoSize : 0);
            if (!SetWindowPos(handle, IntPtr.Zero, original.X, original.Y, original.Width, original.Height, flags))
                ActivityLog.Write("Windows did not give a window shown without its title bar its frame and place back (Windows error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ").");
            return true;
        }

        private void FitFromOutside(ApplicationIdentity target, Rectangle region)
        {
            FitMaximized(target, region);
            readyApps.Add(new HandledApp { Target = target, Region = region, State = HandledAppState.Ready,
                Error = OutsideOnlyReason(target.WindowClass) ?? String.Empty });
        }

        // A window whose process already has a helper session on another of its windows. The component confines only that
        // one, so this window is fitted from outside even under a Force rule.
        private bool SecondaryWindow(ApplicationIdentity window)
        {
            HelperSession session;
            return sessions.TryGetValue(window.ProcessId, out session) && session.Target.Key != window.Key;
        }

        private bool OutsideFitOnly(ApplicationIdentity target)
        {
            return failed.Contains(target.Key) || OutsideOnlyReason(target.WindowClass) != null;
        }

        // Experiments, off by default (safe-by-default; the shipped build never loads into the browser or by default):
        //   DISPLAYWEAVE_FORCE_CHROMIUM=1 drops the Chromium outside-only guard so a browser/Electron app can be opted in.
        //   DISPLAYWEAVE_INJECT_DEFAULT=1 makes automatic handling use the component for eligible apps in their current region.
        // Browser/Electron windows share one window class, and some of them (e.g. VS Code) terminate themselves when loaded
        // into while others (Chrome) do not, and they cannot be told apart from outside. So inject-default does NOT make them
        // eligible on their own (inject-default skips them in TickWindows), but a rule may load one in: the Chromium gate is
        // open by default so a Force rule works without any env var. Set DISPLAYWEAVE_FORCE_CHROMIUM=0 to put the guard back.
        // AttachCore hands the matching permission to the native helper, so the native gate follows this decision.
        internal static readonly bool InjectDefault = EnvEnabled("DISPLAYWEAVE_INJECT_DEFAULT");
        private static readonly bool ForceChromium = Environment.GetEnvironmentVariable("DISPLAYWEAVE_FORCE_CHROMIUM") != "0";
        private static bool EnvEnabled(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            return value != null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
        }

        // Why a window class only ever gets the outside maximize fit; null when its component may be used.
        internal static string OutsideOnlyReason(string windowClass)
        {
            if (!ForceChromium && ChromiumWindowProtection.IsChromiumWindow(windowClass)) return ChromiumWindowProtection.Message;
            if (ShellProcessProtection.IsFolderWindow(windowClass)) return ShellProcessProtection.FolderMessage;
            return null;
        }

        // A fitted window stays in its region under a MaximizeInRegion rule or automatic handling,
        // or under a Force rule while the component does not handle it.
        internal static bool KeepsMaximizedFit(RegionControlMode mode, bool withoutComponent)
        {
            return mode == RegionControlMode.Maximize || mode == RegionControlMode.Automatic ||
                (mode == RegionControlMode.Force && withoutComponent);
        }

        // Windows no longer fitted by a rule or the automatic fallback go back to filling their monitor.
        private void ReturnUnruledMaximized(ApplicationRules rules, LayoutSettings layout, List<Rectangle> layoutRegions)
        {
            foreach (MaximizedFit fit in new List<MaximizedFit>(maximized.Values))
            {
                try
                {
                    ApplicationIdentity current;
                    string error;
                    // A borderless window that is hidden for now is still owed its title bar; other fits start over once shown.
                    if ((fit.Styled ? TryIdentify(fit.Target.Handle, out current, out error) : Inspect(fit.Target.Handle, out current, out error)) &&
                        current.Key == fit.Target.Key)
                    {
                        ApplicationRule rule = MatchingRule(rules, current, layout);
                        Rectangle region;
                        bool resolved = RegionGeometry.TryFindRegion(rule, layout, layoutRegions, out region);
                        RegionControlMode mode = AutomaticRegionPolicy.Decide(layout.AutomaticRegions, false, released.Contains(current.ProcessKey),
                            rule == null ? (ApplicationAction?)null : rule.Action, resolved);
                        // A Force or Maximize rule that pins no region keeps the fit in the app's current region, like automatic.
                        if (rule != null && String.IsNullOrEmpty(rule.ZoneId) && !released.Contains(current.ProcessKey) &&
                            (rule.Action == ApplicationAction.ForceFullscreen || rule.Action == ApplicationAction.MaximizeInRegion))
                            mode = RegionControlMode.Automatic;
                        if (fit.Styled ? mode == RegionControlMode.Borderless : KeepsMaximizedFit(mode, SecondaryWindow(current) || OutsideFitOnly(current))) continue;
                        if (!ReturnToMonitor(fit)) continue; // not responding: tried again next tick
                    }
                }
                catch (Exception ex) { Quarantine(fit.Target, ex); } // the other fitted windows are still checked
                ReleaseHost(fit); // no-op unless a clip-host window was not already released by ReturnToMonitor above
                maximized.Remove(fit.Target.Handle);
            }
        }

        private void ReturnAllMaximized()
        {
            List<MaximizedFit> kept = new List<MaximizedFit>();
            foreach (MaximizedFit fit in maximized.Values)
            {
                ApplicationIdentity current;
                string error;
                if (!TryIdentify(fit.Target.Handle, out current, out error) || current.Key != fit.Target.Key)
                    ReleaseHost(fit); // a window that is gone still needs its host torn down
                else if (!ReturnToMonitor(fit))
                {
                    kept.Add(fit); // stays journaled, so a resume or the next start gives its title bar back
                    ActivityLog.Write("The " + Path.GetFileName(fit.Target.ExecutablePath) + " window is not responding, so its title bar comes back later.");
                }
            }
            maximized.Clear();
            foreach (MaximizedFit fit in kept) maximized.Add(fit.Target.Handle, fit);
            SaveJournal();
        }

        // False only when a borderless window is not responding and must be tried again.
        private static bool ReturnToMonitor(MaximizedFit fit)
        {
            IntPtr handle = fit.Target.Handle;
            if (fit.Host != IntPtr.Zero) { ReleaseHost(fit); return true; } // a clip-host window is restored by un-parenting it
            if (fit.Styled) return RestoreBorderless(handle, fit.RemovedStyle, fit.RemovedExStyle, fit.OriginalBounds);
            Rectangle current, wanted, frame;
            DisplayMonitor monitor = DisplayMonitor.FromWindow(handle);
            bool zoomed = IsZoomed(handle);
            // A borderless fullscreen window goes back to covering its whole monitor, taskbar included.
            if (monitor == null || IsIconic(handle) || !TryMaximizedBounds(handle, zoomed ? monitor.WorkingArea : monitor.Bounds,
                out current, out wanted, out frame) || current == wanted || !(zoomed || BorderlessFullscreen(handle, frame, fit))) return true;
            if (!SetWindowPos(handle, IntPtr.Zero, wanted.X, wanted.Y, wanted.Width, wanted.Height, FitFlags))
                ActivityLog.Write("Windows did not return the " + Path.GetFileName(fit.Target.ExecutablePath) + " window to its display (Windows error " +
                    Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ").");
            return true;
        }

        private static bool TryMaximizedBounds(IntPtr handle, Rectangle target, out Rectangle current, out Rectangle wanted, out Rectangle visible)
        {
            current = wanted = visible = Rectangle.Empty;
            NativeRect window, frame;
            if (!GetWindowRect(handle, out window)) return false;
            if (DwmGetWindowAttribute(handle, 9, out frame, Marshal.SizeOf(typeof(NativeRect))) != 0) frame = window; // DWMWA_EXTENDED_FRAME_BOUNDS
            current = Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom);
            visible = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
            wanted = RegionGeometry.MaximizedBounds(current, visible, target);
            return true;
        }

        // A window without a title bar covering its monitor is in borderless (windowed) fullscreen; once fitted, it covers
        // its region instead. Topmost, click-through and never-activated windows are overlays or capture tools: left alone.
        private static bool BorderlessFullscreen(IntPtr handle, Rectangle frame, MaximizedFit fit)
        {
            long style = WindowLong(handle, GwlStyle), extended = WindowLong(handle, GwlExStyle);
            DisplayMonitor monitor = DisplayMonitor.FromWindow(handle);
            return (style & WsCaption) == 0 && (extended & OverlayExStyles) == 0 && monitor != null &&
                (RegionGeometry.NearlyCovers(frame, monitor.Bounds) || (fit != null && (RegionGeometry.NearlyEquals(frame, fit.Region) ||
                // Another display tool can move a fitted fullscreen Chromium window elsewhere when it loses focus. Chromium takes
                // its sizing border away only in fullscreen and puts it back first when leaving, so without it the window is still fullscreen.
                (ChromiumWindowProtection.IsChromiumWindow(fit.Target.WindowClass) && (style & WsThickFrame) == 0))));
        }
    }
}
