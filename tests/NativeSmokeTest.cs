using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using MouseHeatmapApp;

internal static class NativeSmokeTest
{
    private static void CheckNoSiblingOverlaps(Control container, string name)
    {
        List<Control> children = new List<Control>();
        foreach (Control c in container.Controls)
        {
            if (c.Visible && c.Width > 0 && c.Height > 0) children.Add(c);
        }
        for (int i = 0; i < children.Count; i++)
        {
            for (int j = i + 1; j < children.Count; j++)
            {
                Rectangle a = children[i].Bounds;
                Rectangle b = children[j].Bounds;
                if (a.IntersectsWith(b))
                {
                    throw new Exception(string.Format("Overlap in {0}: {1} ({2}) vs {3} ({4})",
                        name, children[i].Text, a, children[j].Text, b));
                }
            }
        }
    }

    [STAThread]
    private static void Main()
    {
        TraceSessionStore store = new TraceSessionStore();
        List<RawMouseEvent> batch = new List<RawMouseEvent>();

        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_LBUTTONDOWN, X = 100, Y = 100, TsMs = 1000 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_LBUTTONUP, X = 102, Y = 101, TsMs = 1050 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_LBUTTONDOWN, X = 180, Y = 220, TsMs = 7000 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_LBUTTONUP, X = 180, Y = 220, TsMs = 7040 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_KEYDOWN, TsMs = 7750 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_KEYDOWN, TsMs = 7900 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_RBUTTONDOWN, X = 200, Y = 200, TsMs = 10000 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_MOUSEMOVE, X = 260, Y = 240, TsMs = 10040 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_RBUTTONUP, X = 350, Y = 300, TsMs = 10100 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_KEYDOWN, TsMs = 10500 });
        batch.Add(new RawMouseEvent { MsgId = Win32Hook.WM_MOUSEMOVE, X = 500, Y = 500, TsMs = 12000 });
        store.ProcessBatch(batch);

        QueryResult q = store.Query(null, "all", true);
        if (q.Clicks.Count != 2 || q.NormalClickCount != 1 || q.TypingClickCount != 1 || q.Drags.Count != 1 || q.Moves.Count != 1 || q.Wheels.Count != 1 || q.WheelCount != 1)
            throw new Exception("Unexpected classification counts");
        if (q.Clicks[0].IsTypingClick || !q.Clicks[1].IsTypingClick || q.Clicks[1].KeyCount != 2 || q.Wheels[0].Delta != 120)
            throw new Exception("Exclusivity or key count check failed");

        List<MonitorRect> mons = Win32Hook.GetMonitors();
        Rectangle bounds = Win32Hook.GetVirtualBounds(mons);
        using (HeatmapRenderer rend = new HeatmapRenderer())
        {
            rend.RebuildHeatmap(q, bounds, new RenderOptions());
            using (Bitmap bmp = new Bitmap(800, 600))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                rend.DrawScene(g, new Size(800, 600), mons, bounds, q, new RenderOptions(), null, 0.3, 10, 10, null);
            }
        }

        // Verify MainForm layout (no overlapping controls) and x500/x1000/x2000 speed options
        using (MainForm form = new MainForm())
        {
            form.CreateControl();
            form.PerformLayout();
            foreach (Control c in form.Controls)
            {
                if (c is TableLayoutPanel) CheckNoSiblingOverlaps(c, "topBar");
                if (c.Dock == DockStyle.Left && c.Controls.Count > 0) CheckNoSiblingOverlaps(c.Controls[0], "sidebar");
                if (c.Dock == DockStyle.Fill)
                {
                    foreach (Control sub in c.Controls)
                    {
                        if (sub is TableLayoutPanel) CheckNoSiblingOverlaps(sub, "stageBar");
                    }
                }
            }
            FieldInfo fi = typeof(MainForm).GetField("_cmbSpeed", BindingFlags.NonPublic | BindingFlags.Instance);
            ComboBox cmb = (ComboBox)fi.GetValue(form);
            if (cmb.Items.Count != 3 || cmb.Items[0].ToString() != "x500" || cmb.Items[1].ToString() != "x1000" || cmb.Items[2].ToString() != "x2000")
                throw new Exception("Unexpected speed options");
        }

        store.ResetAll();
        QueryResult q2 = store.Query(null, "all", true);
        if (q2.Clicks.Count != 0 || q2.Drags.Count != 0 || q2.Moves.Count != 0 || q2.Wheels.Count != 0)
            throw new Exception("ResetAll did not clear dataset");

        Console.WriteLine("NativeSmokeTest OK: normal={0} typing={1} drags={2} wheels={3} moves={4} mons={5} layout=OK speeds=x500/x1000/x2000",
            q.NormalClickCount, q.TypingClickCount, q.Drags.Count, q.Wheels.Count, q.Moves.Count, mons.Count);
    }
}
