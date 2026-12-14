using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes;

/// <summary>Small eye icon button: slashed eye = text hidden, plain eye = text visible.</summary>
public class EyeButton : Control
{
    public bool Slashed = true;

    public EyeButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Width = 32;
        TabStop = false;
        BackColor = SystemColors.Window;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = Width / 2f;
        float cy = Height / 2f;
        using (var pen = new Pen(Color.Gray, 2f))
        using (var br = new SolidBrush(Color.Gray))
        {
            g.DrawEllipse(pen, cx - 9, cy - 5, 18, 10);
            g.FillEllipse(br, cx - 3, cy - 3, 6, 6);
            if (Slashed) g.DrawLine(pen, cx - 9, cy + 7, cx + 9, cy - 7);
        }
    }
}

/// <summary>Password text box with an eye icon on the right to show/hide what was typed.</summary>
public class PwBox : Panel
{
    public TextBox Box = new TextBox();
    readonly EyeButton eye = new EyeButton();
    public event EventHandler EnterPressed;

    public PwBox()
    {
        Height = 28;
        MinimumSize = new Size(0, 28);
        Box.UseSystemPasswordChar = true;
        Box.Dock = DockStyle.Fill;
        Controls.Add(Box);
        eye.Dock = DockStyle.Right;
        Controls.Add(eye);
        eye.Click += (_, _) => SetRevealed(Box.UseSystemPasswordChar);
        Box.KeyDown += (_, ev) =>
        {
            if (ev.KeyCode == Keys.Enter)
            {
                ev.SuppressKeyPress = true;
                if (EnterPressed != null) EnterPressed(this, EventArgs.Empty);
            }
        };
    }

    public void SetRevealed(bool visible)
    {
        Box.UseSystemPasswordChar = !visible;
        eye.Slashed = !visible;
        eye.Invalidate();
    }

    public override string Text
    {
        get { return Box.Text; }
        set { Box.Text = value; }
    }
}

public static class UI
{
    public static Label Lbl(string text, float size = 0, bool bold = false, int wrap = 460)
    {
        var l = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(wrap, 0),
            Margin = new Padding(0, 6, 0, 6)
        };
        if (size > 0 || bold)
        {
            l.Font = new Font(l.Font.FontFamily, size > 0 ? size : l.Font.Size, bold ? FontStyle.Bold : FontStyle.Regular);
        }
        return l;
    }

    public static Button Btn(string text, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 4, 8, 4)
        };
        if (onClick != null) b.Click += onClick;
        return b;
    }

    public static TableLayoutPanel Table(bool scroll)
    {
        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(20),
            AutoScroll = scroll
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }

    public static void Row(TableLayoutPanel t, Control c)
    {
        if (c is Button || c is Label || c is FlowLayoutPanel) c.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        else c.Dock = DockStyle.Fill;
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.Controls.Add(c, 0, t.RowStyles.Count - 1);
    }

    public static void FillRow(TableLayoutPanel t, Control c)
    {
        c.Dock = DockStyle.Fill;
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.Controls.Add(c, 0, t.RowStyles.Count - 1);
    }

    public static PwBox PwRow(TableLayoutPanel t, string hint)
    {
        Row(t, Lbl(hint, 0, false));
        var p = new PwBox();
        Row(t, p);
        return p;
    }

    public static void Info(IWin32Window owner, string msg)
    {
        MessageBox.Show(owner, msg, "Pocket Notes", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static bool Confirm(IWin32Window owner, string msg)
    {
        return MessageBox.Show(owner, msg, "Pocket Notes", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
    }

    /// <summary>Dialog with one eye-enabled password box per hint. Returns the values, or null if cancelled.</summary>
    public static string[] Ask(IWin32Window owner, string title, string note, params string[] hints)
    {
        using (var f = new Form())
        {
            f.Text = title;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterParent;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            int h = 40 + (note != null ? 90 : 0) + hints.Length * 66 + 60;
            if (h > 680) h = 680;
            f.ClientSize = new Size(460, h);

            var t = Table(true);
            t.Padding = new Padding(14, 8, 14, 8);
            f.Controls.Add(t);
            if (note != null) Row(t, Lbl(note, 0, false, 420));
            var boxes = new List<PwBox>();
            foreach (string hint in hints)
            {
                Row(t, Lbl(hint, 0, false, 420));
                var pb = new PwBox();
                Row(t, pb);
                boxes.Add(pb);
            }
            var bar = new FlowLayoutPanel { AutoSize = true };
            var ok = Btn("OK", null);
            ok.DialogResult = DialogResult.OK;
            var cancel = Btn("Cancel", null);
            cancel.DialogResult = DialogResult.Cancel;
            bar.Controls.Add(ok);
            bar.Controls.Add(cancel);
            Row(t, bar);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            f.Shown += (_, _) => boxes[0].Box.Focus();

            if (f.ShowDialog(owner) != DialogResult.OK) return null;
            return boxes.Select(x => x.Text).ToArray();
        }
    }
}

/// <summary>Copies secrets to the clipboard, asks Windows not to keep them in clipboard history, and clears them later.</summary>
public static class ClipGuard
{
    static string lastText;
    static DateTime at;

    public static void Copy(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            var d = new DataObject();
            d.SetText(text);
            d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 1 }));
            d.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            d.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            Clipboard.SetDataObject(d, true);
        }
        catch (Exception)
        {
            try { Clipboard.SetText(text); } catch (Exception) { }
        }
        lastText = text;
        at = DateTime.Now;
    }

    public static void Tick()
    {
        int secs = Store.Config.ClipSeconds;
        if (lastText != null && secs > 0 && (DateTime.Now - at).TotalSeconds >= secs) ClearNow();
    }

    public static void ClearNow()
    {
        if (lastText == null) return;
        try
        {
            if (Clipboard.ContainsText() && Clipboard.GetText() == lastText) Clipboard.Clear();
        }
        catch (Exception) { }
        lastText = null;
    }
}
