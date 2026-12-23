using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace DisplayWeave
{
    public static partial class RuleTests
    {
        // The settings window itself, started in the tray with an empty data folder. Its handling is limited to a program
        // that does not exist, so it never changes a window of the person running the tests.
        private const string NoProgram = @"C:\DisplayWeave-self-test\None.exe";

        private static void InterfaceTests(Action<string, Action> test)
        {
            test("A display change pauses handling until the display is back, unless the user paused it", delegate
            {
                InSettingsWindow(delegate(MainForm window)
                {
                    FullscreenController engine = window.Service.Engine;
                    SendMessage(window.Handle, 0x007E, IntPtr.Zero, IntPtr.Zero); // WM_DISPLAYCHANGE; the display is as it was
                    Assert(engine.Paused, "A display change did not pause handling.");
                    Assert(WaitFor(delegate { return !engine.Paused; }), "Handling did not resume although the display is back.");
                    SendMessage(window.Handle, 0x007E, IntPtr.Zero, IntPtr.Zero);
                    window.PauseFullscreenRules(); // the user's own pause
                    DateTime end = DateTime.UtcNow.AddMilliseconds(2500); // two ticks of a window in the tray
                    WaitFor(delegate { return DateTime.UtcNow > end; });
                    Assert(engine.Paused, "Handling resumed although the user had paused it.");
                });
            });
            test("While DisplayWeave waits for the display, its messages name the button that ends the wait", delegate
            {
                InSettingsWindow(delegate(MainForm window)
                {
                    Assert(FindButton(window, "Save layout") != null && FindButton(window, "Use this display size") == null, "The Save layout button is not there.");
                    SendMessage(window.Handle, 0x007E, IntPtr.Zero, IntPtr.Zero); // WM_DISPLAYCHANGE
                    string changed = ActivityLog.Tail(1)[0];
                    window.ResumeHandling(); // as the Resume button, the tray menu and the shortcut do
                    string resumed = ActivityLog.Tail(1)[0];
                    Assert(window.Service.Engine.Paused && changed != resumed, "Resume handling did not say that it waits for the display.");
                    Assert(FindButton(window, "Use this display size") != null && FindButton(window, "Save layout") == null, "The button does not offer the display's size.");
                    Assert(changed.EndsWith("choose Use this display size.") && resumed.EndsWith("choose Use this display size."),
                        "A message names another button: " + changed + " / " + resumed);
                });
            });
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

        // A setup that was checked and then waited for the window to close.
        private static void UpdateTests(Action<string, Action> test)
        {
            test("A downloaded setup that is gone or cannot be opened is reported and downloaded again", delegate
            {
                InSettingsWindow(delegate(MainForm window)
                {
                    string gone = Path.Combine(Path.GetTempPath(), "DisplayWeave-" + Guid.NewGuid().ToString("N") + ".exe");
                    window.UpdateDownloaded(gone, "9.9.8", null);
                    Assert(window.UpdateNotice.StartsWith("Could not open the DisplayWeave 9.9.8 setup: ") && window.UpdateNotice.EndsWith("downloaded again at the next check."),
                        "A missing setup was not reported: " + window.UpdateNotice);
                    Assert(window.NextUpdateCheck <= DateTime.UtcNow, "A missing setup is not downloaded again soon.");
                    Directory.CreateDirectory(gone); // opening a folder as a file is refused with "access denied"
                    try { window.UpdateDownloaded(gone, "9.9.9", null); }
                    finally { Directory.Delete(gone); }
                    Assert(window.UpdateNotice.StartsWith("Could not open the DisplayWeave 9.9.9 setup: "), "A refused setup was not reported: " + window.UpdateNotice);
                    Assert(window.NextUpdateCheck > DateTime.UtcNow.AddMinutes(50), "A refused setup is downloaded again every minute.");
                });
            });
        }

        // Presses keys in the shortcut dialog's box, as the keyboard's messages do, and says what they did.
        private static void ShortcutDialogTests(Action<string, Action> test)
        {
            test("Tab leaves the shortcut box, Esc closes its dialog, and Ctrl+Tab is still captured", delegate
            {
                string reached = null, captured = null;
                bool closedByEscape = true;
                Queue<Action<Form>> steps = new Queue<Action<Form>>();
                Action<Form, int> press = delegate(Form dialog, int key)
                {
                    PostMessage(dialog.ActiveControl.Handle, 0x0100, new IntPtr(key), IntPtr.Zero); // WM_KEYDOWN
                };
                steps.Enqueue(delegate(Form dialog)
                {
                    byte[] control = new byte[256];
                    control[0x11] = 0x80;
                    SetKeyboardState(control); // holds Ctrl
                    press(dialog, 0x09); // Tab
                });
                steps.Enqueue(delegate(Form dialog)
                {
                    SetKeyboardState(new byte[256]);
                    captured = dialog.ActiveControl.AccessibleName + ": " + dialog.ActiveControl.Text;
                    press(dialog, 0x09);
                });
                steps.Enqueue(delegate(Form dialog)
                {
                    reached = dialog.ActiveControl.AccessibleName;
                    dialog.SelectNextControl(dialog.ActiveControl, false, true, true, true); // back to the box
                    press(dialog, 0x1B); // Esc
                });
                steps.Enqueue(delegate(Form dialog) { closedByEscape = false; dialog.Close(); });
                using (System.Drawing.Font font = new System.Drawing.Font("Segoe UI", 9))
                using (Timer timer = new Timer { Interval = 200 })
                {
                    timer.Tick += delegate
                    {
                        foreach (Form dialog in Application.OpenForms)
                            if (dialog.Text == "Add a keyboard shortcut") { if (steps.Count > 0) steps.Dequeue()(dialog); break; }
                    };
                    timer.Start();
                    Assert(ShortcutDialog.Ask(null, font, 3, new List<string> { "Default" }, new List<Shortcut>()) == null, "The cancelled dialog returned a shortcut.");
                }
                Assert(captured != null && captured.StartsWith("Shortcut keys") && captured.EndsWith(MainForm.Describe(new Shortcut { Modifiers = Shortcut.Control, Key = 0x09 })),
                    "Ctrl+Tab was not captured: " + captured);
                Assert(reached == "What it does", "Tab did not leave the box: " + reached);
                Assert(closedByEscape, "Esc did not close the dialog.");
            });
            test("The shortcut box captures keys pressed with Ctrl or Alt, also Tab and Esc", delegate
            {
                foreach (Keys key in new[] { Keys.Tab, Keys.Escape, Keys.D1 })
                    foreach (Keys modifier in new[] { Keys.Control, Keys.Alt })
                        Assert(!ShortcutDialog.LeavesBox(key | modifier) && !ShortcutDialog.LeavesBox(key | modifier | Keys.Shift), modifier + " + " + key + " is not captured.");
                Assert(!ShortcutDialog.LeavesBox(Keys.Return) && ShortcutDialog.LeavesBox(Keys.Tab | Keys.Shift),
                    "Enter must stay in the box and Shift+Tab leave it.");
            });
        }

        private static Button FindButton(Control parent, string text)
        {
            foreach (Control control in parent.Controls)
            {
                Button button = control as Button;
                if (button != null && button.Text == text) return button;
                button = FindButton(control, text);
                if (button != null) return button;
            }
            return null;
        }

        // Lets the window's timer run until the condition holds, for up to five seconds.
        private static bool WaitFor(Func<bool> condition)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) return false;
                Application.DoEvents();
                System.Threading.Thread.Sleep(20);
            }
            return true;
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
