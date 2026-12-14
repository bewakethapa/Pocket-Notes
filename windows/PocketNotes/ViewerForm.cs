using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes;

/// <summary>Read-only view of an entry that uses a different set of passwords. OK result = import it.</summary>
public class ViewerForm : Form
{
    public ViewerForm(string rawTitle, string rawBody)
    {
        var parts = Store.SplitTitle(rawTitle);
        string readable = rawBody;
        if (parts.Item1 == 'L')
        {
            string u, p, n;
            if (Store.ParseLogin(rawBody, out u, out p, out n))
            {
                readable = "Username: " + u + "\n\nPassword: " + p + "\n\n" + n;
            }
        }
        readable = readable.Replace("\r\n", "\n").Replace("\n", "\r\n");

        Text = "Entry (read-only)";
        ClientSize = new Size(560, 520);
        MinimumSize = new Size(420, 360);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        var t = UI.Table(false);
        Controls.Add(t);
        string shown = string.IsNullOrWhiteSpace(parts.Item2) ? "(untitled)" : parts.Item2;
        UI.Row(t, UI.Lbl("[" + Store.TypeName(parts.Item1) + "] " + shown, 12, true));
        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Text = readable
        };
        UI.FillRow(t, box);
        var bar = new FlowLayoutPanel { AutoSize = true };
        var import = UI.Btn("Import into this vault", null);
        import.DialogResult = DialogResult.OK;
        var close = UI.Btn("Close", null);
        close.DialogResult = DialogResult.Cancel;
        bar.Controls.Add(import);
        bar.Controls.Add(close);
        UI.Row(t, bar);
        CancelButton = close;
    }
}
