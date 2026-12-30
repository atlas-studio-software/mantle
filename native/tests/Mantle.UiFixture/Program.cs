// The UI tests' "running app" (see the .csproj): Mantle.UiFixture <title> <x> <y> [-fail <text>].
// Shows one 420x280 window titled <title> at (x, y), then writes "HWND <n>" to its standard output, which
// Host.Fixture waits for. Each key it gets is "KEY <code>" on the same output, and each time another window takes the front
// from it is "OFF <count>": a game feels that at once, however soon the front comes back. F7 hides the pointer over it and F8 shows it
// again, as a game that steers with the mouse does. F6 stops its thread for 14 s (an app that is busy, then hung) and from F9 on it undoes a
// maximize at once. F5 gives it a smallest size (640x460).
// F3 makes it plain white, F2 white with thin black upright lines, F4 a picture that never stands still (white and yellow in turn), and F11
// hides it from every screen capture, as a password app does. Each press of a mouse button is "CLICK <x> <y>". Any problem goes to the error output with a non-zero exit, so Host.Fixture can say why.
using System.Globalization;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

    [STAThread]
    static int Main(string[] args)
    {
        int fail = Array.IndexOf(args, "-fail");
        if (fail >= 0)
        {
            Console.Error.WriteLine(fail + 1 < args.Length ? args[fail + 1] : "-fail without a text");
            Console.Error.Flush();
            return 3;
        }
        // Window layouts (lane n-layouts) start a missing app by its path alone, with no arguments. A copy of this exe under
        // this one name (LayoutsTests makes it) then shows its window at a fixed place; any other name still needs all three.
        if (args.Length == 0 && Path.GetFileName(Environment.ProcessPath) == "mantle-layouts-fixture.exe")
            args = ["Mantle layouts fixture", "160", "160"];
        if (args.Length != 3
            || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
        {
            Console.Error.WriteLine("usage: Mantle.UiFixture <title> <x> <y> [-fail <text>]; got: " + string.Join(" | ", args));
            Console.Error.Flush();
            return 2;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new Form
        {
            Text = args[0],
            StartPosition = FormStartPosition.Manual,
            Location = new Point(x, y),
            Size = new Size(420, 280),
        };
        form.Shown += (_, _) =>
        {
            Console.Out.WriteLine("HWND " + form.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
        };
        int off = 0;
        form.Deactivate += (_, _) =>
        {
            Console.Out.WriteLine("OFF " + (++off).ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
        };
        form.MouseDown += (_, e) =>
        {
            Console.Out.WriteLine("CLICK " + e.X.ToString(CultureInfo.InvariantCulture) + " " + e.Y.ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
        };
        using var turn = new System.Windows.Forms.Timer { Interval = 60 };
        turn.Tick += (_, _) => form.BackColor = form.BackColor == Color.Yellow ? Color.White : Color.Yellow;
        form.KeyPreview = true;
        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F7) Cursor.Hide();
            else if (e.KeyCode == Keys.F8) Cursor.Show();
            else if (e.KeyCode == Keys.F3) form.BackColor = Color.White;
            else if (e.KeyCode == Keys.F2)
            {
                form.BackColor = Color.White;
                form.Paint += (_, p) => { for (int at = 4; at < form.ClientSize.Width; at += 12) p.Graphics.FillRectangle(Brushes.Black, at, 0, 2, form.ClientSize.Height); };
                form.Resize += (_, _) => form.Invalidate();
                form.Invalidate();
            }
            else if (e.KeyCode == Keys.F4) turn.Start();
            else if (e.KeyCode == Keys.F11) SetWindowDisplayAffinity(form.Handle, 0x11);   // WDA_EXCLUDEFROMCAPTURE
            else if (e.KeyCode == Keys.F5) form.MinimumSize = new Size(640, 460);
            else if (e.KeyCode == Keys.F6) Thread.Sleep(14000);
            else if (e.KeyCode == Keys.F9) form.Resize += (_, _) => { if (form.WindowState == FormWindowState.Maximized) form.WindowState = FormWindowState.Normal; };
            Console.Out.WriteLine("KEY " + ((int)e.KeyCode).ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
        };
        Application.Run(form);
        return 0;
    }
}
