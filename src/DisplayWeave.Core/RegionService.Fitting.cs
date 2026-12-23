using System.Collections.Generic;
using System.Drawing;

namespace DisplayWeave
{
    // The layout on a display that is another size for a while. Fitting pins to a size moves them onto its grid, so every
    // size starts from the pins the user set, and saves keep those until the user takes the fitted ones.
    public sealed partial class RegionService
    {
        private sealed class LayoutFit
        {
            internal LayoutSettings Edited; // the pins as the user last set them; null when Layout holds them
            internal bool Accepted = true;  // false while Layout holds pins fitted to a size the user did not take
            internal Size Area, Home;       // the size Layout is fitted to, and the size the user's pins are for; empty when unknown
        }

        private LayoutFit fit = new LayoutFit();

        // The display area size the user's pins are for; empty until KeepFit when no fit came before it.
        public Size LayoutSize { get { return fit.Home; } }

        // Fits the layout to a display area for editing and handling. Another size leaves the user's pins as they are.
        public RulerLayout FitLayout(Rectangle area)
        {
            if (fit.Edited == null)
            {
                fit.Edited = new LayoutSettings();
                fit.Edited.CopyFrom(Layout);
                fit.Home = fit.Area;
            }
            else TakePins(Layout, fit.Edited);
            if (area.Size != fit.Area) fit.Accepted = false;
            fit.Area = area.Size;
            return new RulerLayout(Layout, area);
        }

        // The user takes the layout as fitted, or it was made for this size: saves write it from now on.
        public void KeepFit()
        {
            fit.Accepted = true;
            if (fit.Home.IsEmpty) fit.Home = fit.Area;
        }

        // Call when the user changes pins: Layout now holds the only ones.
        public void PinsEdited()
        {
            fit = new LayoutFit { Area = fit.Area };
        }

        private static void TakePins(LayoutSettings to, LayoutSettings from)
        {
            to.Zones = new List<Zone>(from.Zones);
            to.GridStepPixels = from.GridStepPixels;
        }

        // What a layout file gets, with the monitor it is for, so RebindMonitor can find it again.
        private LayoutSettings LayoutToSave()
        {
            DisplayMonitor monitor = DisplayMonitor.Find(Layout.MonitorDevice);
            if (monitor != null)
            {
                Layout.MonitorId = monitor.DeviceId;
                Size area = (Layout.UseWorkArea ? monitor.WorkingArea : monitor.Bounds).Size;
                if (fit.Accepted && (fit.Area.IsEmpty || fit.Area == area))
                {
                    Layout.MonitorWidth = monitor.Bounds.Width;
                    Layout.MonitorHeight = monitor.Bounds.Height;
                }
            }
            if (fit.Accepted) return Layout;
            LayoutSettings saved = new LayoutSettings();
            saved.CopyFrom(Layout);
            TakePins(saved, fit.Edited);
            return saved;
        }
    }
}
