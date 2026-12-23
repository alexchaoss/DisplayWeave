using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;

namespace DisplayWeave
{
    public static partial class RuleTests
    {
        // Apps with a helper session. Its helper is a stand-in that only waits for input, so nothing is loaded into any app.
        private static void SessionTests(Action<string, Action> test)
        {
            test("A second window of an app with a Force rule is fitted once and stays put beside the component's window", delegate
            {
                using (System.Windows.Forms.Form first = new System.Windows.Forms.Form())
                using (RefusingWindow second = new RefusingWindow())
                {
                    DisplayMonitor primary = DisplayMonitor.FromRectangle(new Rectangle(0, 0, 1, 1));
                    LayoutSettings layout = new LayoutSettings { MonitorDevice = primary.DeviceName };
                    Rectangle region = layout.Zones[0].ToPixels(primary.WorkingArea);
                    ApplicationIdentity main = OwnWindow(first.Handle), other = OwnWindow(second.Handle);
                    ApplicationRules rules = new ApplicationRules();
                    ApplicationRule rule = Rule(main.ExecutablePath, main.WindowClass, ApplicationAction.ForceFullscreen);
                    rule.MonitorDevice = primary.DeviceName; rule.ZoneId = layout.Zones[0].Id;
                    rules.Rules.Add(rule);
                    WindowCandidate[] windows = { new WindowCandidate { Handle = main.Handle, Title = "First", Identity = main },
                        new WindowCandidate { Handle = other.Handle, Title = "Second", Identity = other } };
                    using (FullscreenController controller = new FullscreenController())
                    {
                        controller.ShiftHeld = delegate { return false; };
                        controller.Inspect = InspectOwn(main, other);
                        controller.sessions.Add(main.ProcessId, StandInSession(main, layout, "set /p line="));
                        controller.Tick(windows, rules, layout);
                        Assert(second.VisibleFrame == region, "The second window was not fitted: " + second.VisibleFrame + " instead of " + region + ".");
                        int moves = second.Moves;
                        for (int i = 0; i < 4; i++) controller.Tick(windows, rules, layout);
                        Assert(second.VisibleFrame == region && second.Moves == moves, "The fitted second window was moved " + (second.Moves - moves) + " more times in 4 ticks.");
                        Assert(controller.Count == 1 && controller.sessions[main.ProcessId].Target == main, "The second window disturbed the first one's component.");
                        // The fit still ends with the rule.
                        rule.Action = ApplicationAction.Ignore;
                        controller.Tick(windows, rules, layout);
                        Assert(second.VisibleFrame == primary.WorkingArea, "An ignored second window did not go back to its monitor: " + second.VisibleFrame + ".");
                    }
                }
            });
        }

        // A window of this process, described as another app's.
        private static ApplicationIdentity OwnWindow(IntPtr handle)
        {
            return new ApplicationIdentity { ExecutablePath = @"C:\Apps\Editor.exe", WindowClass = "EditorWindow",
                ProcessId = (uint)Process.GetCurrentProcess().Id, CreationTime = 1, Handle = handle };
        }

        // Finds these windows again on later ticks, as TryInspect does for windows of other processes.
        private static FullscreenController.WindowInspector InspectOwn(params ApplicationIdentity[] windows)
        {
            return delegate(IntPtr handle, out ApplicationIdentity identity, out string error)
            {
                error = String.Empty;
                identity = Array.Find(windows, delegate(ApplicationIdentity window) { return window.Handle == handle; });
                return identity != null && IsWindow(handle);
            };
        }

        // A working session on region 1 whose helper is a command prompt running the given command.
        private static HelperSession StandInSession(ApplicationIdentity target, LayoutSettings layout, string command)
        {
            List<Rectangle> regions;
            string layoutKey = null;
            Assert(RegionGeometry.TryResolveLayout(layout, out regions) && HelperProtocol.TrySerializeRegions(regions, regions[0], out layoutKey), "The test layout is invalid.");
            ProcessStartInfo start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q /c \"" + command + "\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
            return new HelperSession { Target = target, Region = regions[0], LayoutKey = layoutKey, Started = DateTime.UtcNow, Ready = true, Host = Process.Start(start) };
        }
    }
}
