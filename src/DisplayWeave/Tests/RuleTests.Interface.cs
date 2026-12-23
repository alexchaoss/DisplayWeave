using System;
using System.IO;

namespace DisplayWeave
{
    public static partial class RuleTests
    {
        // The settings window itself, started in the tray with an empty data folder. Its handling is limited to a program
        // that does not exist, so it never changes a window of the person running the tests.
        private const string NoProgram = @"C:\DisplayWeave-self-test\None.exe";

        private static void InterfaceTests(Action<string, Action> test)
        {
            test("Handling goes on when a sign-out is cancelled, and stops when the session ends", delegate
            {
                InSettingsWindow(delegate(MainForm window)
                {
                    WindowCandidate app = new WindowCandidate { Handle = window.Handle, Title = "App",
                        Identity = new ApplicationIdentity { ExecutablePath = NoProgram, WindowClass = "AppWindow", ProcessId = 5, CreationTime = 1, Handle = window.Handle } };
                    ApplicationRules rules = new ApplicationRules();
                    FullscreenController engine = window.Service.Engine;
                    Func<bool> handles = delegate
                    {
                        bool handled = false;
                        engine.FaultForTests = delegate { handled = true; };
                        engine.Tick(new[] { app }, rules, window.Service.Layout);
                        return handled;
                    };
                    Assert(handles(), "The settings window does not handle an app to begin with.");
                    Assert(SendMessage(window.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero) == new IntPtr(1), "The window refused a sign-out."); // WM_QUERYENDSESSION
                    SendMessage(window.Handle, 0x0016, IntPtr.Zero, IntPtr.Zero); // WM_ENDSESSION: another app cancelled it
                    Assert(!window.IsDisposed && handles(), "Handling stopped although the sign-out was cancelled.");
                    Assert(!ActivityLog.Tail(40).Exists(delegate(string line) { return line.EndsWith("DisplayWeave exited."); }), "The log says DisplayWeave exited.");
                    SendMessage(window.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero);
                    SendMessage(window.Handle, 0x0016, new IntPtr(1), IntPtr.Zero); // the session ends
                    Assert(!handles() && ActivityLog.Tail(1)[0].EndsWith("DisplayWeave exited."), "The end of the session did not stop handling.");
                });
            });
        }

        private static void InSettingsWindow(Action<MainForm> body, Action<string> prepare = null)
        {
            string directory = Path.Combine(Path.GetTempPath(), "DisplayWeave-window-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                if (prepare != null) prepare(directory);
                using (MainForm window = new MainForm(NoProgram, directory, true))
                {
                    window.Visible = true; // stays in the tray, as with --minimized, but gets its window handle
                    body(window);
                }
            }
            finally { ActivityLog.Open(null); Directory.Delete(directory, true); }
        }
    }
}
