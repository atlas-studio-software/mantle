using System.Drawing;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Badges;

/// The Helm badge rows that are about the screen (docs/parity/bar.md BAR-1027, 1028, 1036, lane n-bar-game): the
/// tooltip's line is replaced and never stacked, the disc is the theme's accent or warn in light and in dark, and
/// "9+" gets the wide pill.
public partial class HelmBadgeTests
{
    /// The screen pixels within 14 of a colour on each channel: how many, and how wide the columns that hold them reach.
    static (int Count, int Width) Ink(AutomationElement cell, Color want)
    {
        var r = cell.BoundingRectangle;
        r.Inflate(10, 4);
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int n = 0, lo = int.MaxValue, hi = -1;
        for (int i = 0; i < px.Length; i += 4) {
            if (Math.Abs(px[i] - want.B) > 14 || Math.Abs(px[i + 1] - want.G) > 14 || Math.Abs(px[i + 2] - want.R) > 14) continue;
            int x = i / 4 % r.Width;
            n++; lo = Math.Min(lo, x); hi = Math.Max(hi, x);
        }
        return (n, hi < 0 ? 0 : hi - lo + 1);
    }

    /// The last tooltip the log gives for the first cell, line by line.
    static string[] TipLines(string dir)
    {
        const string head = "helmbadge: bar.app.0's tooltip is: ";
        string last = FrameProbe.Log(dir).Split('\n').LastOrDefault(l => l.Contains(head, StringComparison.Ordinal)) ?? "";
        return last.Length == 0 ? Array.Empty<string>() : last[(last.IndexOf(head, StringComparison.Ordinal) + head.Length)..].TrimEnd('\r').Split(" / ");
    }

    [DataTestMethod]
    [DataRow("light", "#083F49", "#4C3300")]
    [DataRow("dark", "#A9E7ED", "#E3C47E")]
    public void The_disc_wears_the_themes_colours_and_the_tooltips_line_is_replaced_never_stacked(string theme, string accent, string warning)
    {
        Color acc = ColorTranslator.FromHtml(accent), warn = ColorTranslator.FromHtml(warning);
        string tag = Guid.NewGuid().ToString("N")[..6], profile = "helmbadge-" + theme;
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        string bdir = Path.Combine(Path.GetTempPath(), "mantle-hb-ui-" + tag);
        Directory.CreateDirectory(bdir);
        string badge = Path.Combine(bdir, "badge.json");
        Write(badge, "{\"v\":1,\"waiting\":2}");
        Directory.CreateDirectory(Path.Combine(ud, "features"));
        File.WriteAllText(Path.Combine(ud, "features", "helmbadge.json"),
            "{\"sources\":[{\"exe\":\"charmap.exe\",\"file\":" + JsonSerializer.Serialize(badge) + ",\"label\":\"Char Map\"}]}");
        string dir = FrameProbe.NewDir(profile);
        try {
            using var app = BarApp.Launch(profile, theme, env: new Dictionary<string, string> { ["MANTLE_TEST_PINS_DIR"] = Pins("hbr-" + tag) }, extra: new[] { "--bench-out=" + dir });
            FrameProbe.CursorAway();   // no hover tint on the cell
            int parts = 0;
            void Tip(string line, string why)
            {
                Assert.IsTrue(Host.Until(() => TipLines(dir).LastOrDefault() == line, 15000), $"{why}: the tooltip is \"{string.Join(" / ", TipLines(dir))}\"");
                int now = TipLines(dir).Length;
                if (parts == 0) parts = now;
                Assert.AreEqual(parts, now, $"{why}: the line was stacked, not replaced: \"{string.Join(" / ", TipLines(dir))}\"");
            }

            Tip("2 need you: 2 waiting", "two waiting");
            var cell = app.Find("bar.app.0");
            string app0 = cell.Name.Split(", ")[0];
            // the pixels below are the screen's: the runner's taskbar must not lie over the bar (a --test run leaves it be)
            var box = cell.BoundingRectangle;
            QuickSettings.QsClick.Clear(new Point(box.X + box.Width / 2, box.Y + box.Height / 2), app.Proc.Id, "the badge's cell");
            void Spoken(string want) => Assert.IsTrue(Host.Until(() => cell.Name == want, 5000), $"a screen reader hears \"{cell.Name}\", not \"{want}\"");
            Spoken(app0 + ", 2 need you: 2 waiting");
            Assert.IsTrue(Host.Until(() => Ink(cell, acc).Count >= 40, 5000), $"{theme}: the disc is not {accent}: {Ink(cell, acc).Count} px of it");

            Write(badge, "{\"v\":1,\"waiting\":1,\"errors\":1}");
            Tip("2 need you: 1 waiting, 1 stopped on an error", "one stopped on an error");
            Assert.IsTrue(Host.Until(() => Ink(cell, warn).Count >= 40, 5000), $"{theme}: the disc is not {warning}: {Ink(cell, warn).Count} px of it");
            int narrow = Ink(cell, warn).Width;

            Write(badge, "{\"v\":1,\"waiting\":11,\"errors\":1}");
            Tip("12 need you: 11 waiting, 1 stopped on an error", "twelve");
            Assert.IsTrue(Host.Until(() => Ink(cell, warn).Width >= narrow + 3, 5000), $"{theme}: \"9+\" has no wide pill: {Ink(cell, warn).Width} px, the one-digit disc is {narrow} px");
            int shown = Ink(cell, warn).Count;
            Spoken(app0 + ", 12 need you: 11 waiting, 1 stopped on an error");
            Host.Screenshot("helmbadge-9plus-" + theme);

            Write(badge, "{not json");
            Tip("Count hidden: its badge file could not be read", "an unreadable file");
            Spoken(app0);
            Assert.IsTrue(Host.Until(() => Ink(cell, warn).Count < shown / 3, 5000), $"{theme}: the disc is still drawn: {Ink(cell, warn).Count} of {shown} px");

            Write(badge, "{\"v\":1,\"waiting\":1}");
            Tip("1 needs you: 1 waiting", "readable again");
        } finally { try { Directory.Delete(bdir, true); } catch (IOException) { } }
    }
}
