using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes;

/// <summary>Edits one entry (Login, Journal or Note). Saves to the same file the Android app would use.</summary>
public class EditorForm : Form
{
    readonly Session S;
    string path;
    readonly char type;
    readonly string initialTitle;
    readonly TextBox title;
    readonly TextBox user;
    readonly TextBox notes;
    readonly PwBox pass;
    bool dirty;
    bool discard;

    static string ToDisplay(string s)
    {
        return s.Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    public EditorForm(Session s, string path, char type, string titleText, string body)
    {
        S = s;
        this.path = path;
        this.type = type;
        initialTitle = titleText;

        Text = Store.TypeName(type);
        ClientSize = new Size(580, type == 'L' ? 640 : 580);
        MinimumSize = new Size(460, 420);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        var t = UI.Table(false);
        Controls.Add(t);
        UI.Row(t, UI.Lbl(Store.TypeName(type), 11, true));

        UI.Row(t, UI.Lbl(type == 'L' ? "Site or app name" : "Title", 0, false));
        title = new TextBox { Text = titleText };
        UI.Row(t, title);

        string notesText = body;
        string u = "";
        string p = "";
        if (type == 'L') Store.ParseLogin(body, out u, out p, out notesText);

        if (type == 'L')
        {
            UI.Row(t, UI.Lbl("Username or email", 0, false));
            user = new TextBox { Text = u };
            UI.Row(t, user);
            UI.Row(t, UI.Lbl("Password", 0, false));
            pass = new PwBox();
            pass.Text = p;
            UI.Row(t, pass);
            var tools = new FlowLayoutPanel { AutoSize = true };
            tools.Controls.Add(UI.Btn("Generate", (_, _) =>
            {
                pass.Text = Store.GeneratePassword();
                pass.SetRevealed(true);
            }));
            tools.Controls.Add(UI.Btn("Copy password", (_, _) => ClipGuard.Copy(pass.Text)));
            tools.Controls.Add(UI.Btn("Copy user", (_, _) => ClipGuard.Copy(user.Text)));
            UI.Row(t, tools);
        }

        UI.Row(t, UI.Lbl(type == 'L' ? "Notes" : "Entry", 0, false));
        notes = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            AcceptsReturn = true,
            WordWrap = true,
            Text = ToDisplay(notesText)
        };
        UI.FillRow(t, notes);

        var bar = new FlowLayoutPanel { AutoSize = true };
        bar.Controls.Add(UI.Btn("Save", (_, _) =>
        {
            if (SaveNow()) Text = Store.TypeName(type) + " - saved";
        }));
        bar.Controls.Add(UI.Btn("Save && close", (_, _) =>
        {
            if (SaveNow()) Close();
        }));
        bar.Controls.Add(UI.Btn("Discard", (_, _) =>
        {
            discard = true;
            Close();
        }));
        UI.Row(t, bar);

        title.TextChanged += (_, _) => dirty = true;
        notes.TextChanged += (_, _) => dirty = true;
        if (user != null) user.TextChanged += (_, _) => dirty = true;
        if (pass != null) pass.Box.TextChanged += (_, _) => dirty = true;
    }

    bool SaveNow()
    {
        if (S.Key1 == null || S.Key2 == null) return false;
        string t = title.Text.Trim();
        string n = notes.Text.Replace("\r\n", "\n");
        string body;
        bool empty;
        if (type == 'L')
        {
            body = Store.MakeLoginBody(user.Text, pass.Text, n);
            empty = user.Text.Length == 0 && pass.Text.Length == 0 && string.IsNullOrWhiteSpace(n);
        }
        else
        {
            body = n;
            empty = string.IsNullOrWhiteSpace(n);
        }
        if (empty && (t.Length == 0 || (path == null && t == initialTitle))) return true; // nothing to save

        string shownTitle;
        if (t.Length > 0)
        {
            shownTitle = t;
        }
        else if (type == 'L')
        {
            shownTitle = "(untitled)";
        }
        else
        {
            shownTitle = n.Trim().Split('\n')[0].TrimEnd('\r');
            if (shownTitle.Length > 40) shownTitle = shownTitle.Substring(0, 40);
        }

        try
        {
            bool copied;
            path = Store.SaveEntry(S, path, type, shownTitle, body, out copied);
            dirty = false;
            if (copied) UI.Info(this, "The original file is read-only. A copy was saved in your notes folder.");
            return true;
        }
        catch (Exception ex)
        {
            UI.Info(this, "Could not save: " + ex.Message);
            return false;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (MainForm.Locking)
        {
            SaveNow();
        }
        else if (dirty && !discard)
        {
            DialogResult r = MessageBox.Show(this, "Save your changes?", "Pocket Notes",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (r == DialogResult.Yes && !SaveNow())
            {
                e.Cancel = true;
                return;
            }
        }
        base.OnFormClosing(e);
    }
}
