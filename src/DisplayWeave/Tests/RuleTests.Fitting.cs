using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace DisplayWeave
{
    public static partial class RuleTests
    {
        // A display that is another size for a while, such as during a remote session, must not change the user's layout.
        private static void FittingTests(Action<string, Action> test)
        {
            Rectangle ultrawide = new Rectangle(0, 0, 7680, 2100), wide = new Rectangle(0, 0, 5120, 1392), small = new Rectangle(0, 0, 1920, 1032),
                tiny = new Rectangle(0, 0, 200, 200);
            test("Pins come back exactly after the display was other sizes for a while", delegate
            {
                InService(delegate(RegionService service)
                {
                    foreach (Rectangle home in new[] { ultrawide, wide })
                        foreach (int[] pins in new[] { new[] { 2000, 3800 }, new[] { 1300, 2600, 4200 } })
                        {
                            SetPins(service, home, pins);
                            string before = Describe(service);
                            foreach (Rectangle other in new[] { small, new Rectangle(0, 0, 2560, 1392), tiny, small }) service.FitLayout(other);
                            Assert(Describe(service) != before, "The test sizes do not move any pin.");
                            Assert(!service.FitLayout(home).WasRepaired && Describe(service) == before && service.LayoutSize == home.Size,
                                "The layout became " + Describe(service) + " instead of " + before + ".");
                        }
                });
            });
            test("Saving while the display is another size keeps the user's pins, regions and rules", delegate
            {
                InService(delegate(RegionService service)
                {
                    SetPins(service, ultrawide, new[] { 2000, 5700 });
                    service.Layout.MonitorWidth = 7680; service.Layout.MonitorHeight = 2160;
                    string before = Describe(service);
                    ApplicationRule rule = Rule(@"C:\Apps\Game.exe", "GameWindow", ApplicationAction.ForceFullscreen);
                    rule.MonitorDevice = service.Layout.MonitorDevice; rule.ZoneId = service.Layout.Zones[1].Id; rule.ProfileName = "Default";
                    service.Rules.Put(rule);
                    // Too small for three regions: it shows two new ones.
                    service.FitLayout(tiny);
                    Assert(service.Layout.Zones.Count == 2, "The small display still shows " + service.Layout.Zones.Count + " regions.");
                    service.Save();
                    Assert(service.SaveLayout() == null && rule.ZoneId != null, "A rule lost its region while the display was another size.");
                    LayoutSettings saved = LayoutSettings.Load(service.LayoutPath);
                    Assert(Describe(saved) == before && saved.MonitorWidth == 7680 && saved.MonitorHeight == 2160, "The saved layout became " + Describe(saved) + ".");
                    // Another profile and back does the same.
                    service.CreateProfile("Other");
                    service.SwitchProfile("Default");
                    Assert(Describe(service) == before, "The profile became " + Describe(service) + ".");
                });
            });
            test("A layout the user takes at the display's new size is saved, and the old size still comes back", delegate
            {
                InService(delegate(RegionService service)
                {
                    SetPins(service, wide, new[] { 2600 });
                    string before = Describe(service);
                    service.FitLayout(small);
                    string shown = Describe(service);
                    service.KeepFit();
                    service.SaveLayout();
                    Assert(shown != before && Describe(LayoutSettings.Load(service.LayoutPath)) == shown, "The layout the user took was not saved.");
                    service.FitLayout(wide);
                    Assert(Describe(service) == before, "Back at the old size, the layout became " + Describe(service) + ".");
                });
            });
            test("Pins the user changes at the display's new size replace the old ones", delegate
            {
                InService(delegate(RegionService service)
                {
                    SetPins(service, wide, new[] { 1300, 3800 });
                    SetPins(service, small, new[] { 600 });
                    service.SaveLayout();
                    Assert(LayoutSettings.Load(service.LayoutPath).Zones.Count == 2, "The edited layout was not saved.");
                    service.FitLayout(wide);
                    Assert(service.Layout.Zones.Count == 2 && service.LayoutSize == small.Size, "The layout from before the edit came back.");
                });
            });
        }

        private static void InService(Action<RegionService> body)
        {
            string directory = Path.Combine(Path.GetTempPath(), "DisplayWeave-fitting-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try { using (RegionService service = new RegionService(directory)) body(service); }
            finally { Directory.Delete(directory, true); }
        }

        // As the user does it on the Layout tab for a display of this size.
        private static void SetPins(RegionService service, Rectangle area, int[] pins)
        {
            string error;
            RulerLayout ruler = service.FitLayout(area);
            service.PinsEdited();
            while (ruler.VerticalPins.Count > 0) ruler.TryRemoveDivider(true, 0, out error);
            foreach (int pin in pins) Assert(ruler.TryAddDivider(true, pin, out error), "The pin could not be added.");
        }

        private static string Describe(RegionService service) { return Describe(service.Layout); }

        private static string Describe(LayoutSettings layout)
        {
            return layout.GridStepPixels + " px: " + String.Join(", ", layout.Zones.ConvertAll(delegate(Zone zone)
                { return zone.Id.Substring(0, 4) + " at " + zone.X.ToString("R") + " + " + zone.Width.ToString("R"); }).ToArray());
        }
    }
}
