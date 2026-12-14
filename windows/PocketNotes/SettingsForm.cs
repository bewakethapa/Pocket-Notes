using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes;

public class SettingsForm : Form
{
    public bool AddVault;
    readonly Session S;
    readonly Label folderLbl;

    static ComboBox MakeCombo(string[] labels, int[] values, int current, Action<int> set)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        c.Items.AddRange(labels);
        int idx = Array.IndexOf(values, current);
        c.SelectedIndex = idx >= 0 ? idx : 0;
        c.SelectedIndexChanged += (_, _) =>
        {
            set(values[c.SelectedIndex]);
            Store.Save();
        };
        return c;
    }

    public SettingsForm(Session s)
    {
        S = s;
        Text = "Settings";
        ClientSize = new Size(520, 640);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var t = UI.Table(true);
        Controls.Add(t);
        UI.Row(t, UI.Lbl("Settings", 16, true));

        folderLbl = UI.Lbl("Notes folder:\n" + S.Folder, 0, false, 460);
        UI.Row(t, folderLbl);
        UI.Row(t, UI.Btn("Change notes folder", (_, _) => ChangeFolder()));

        UI.Row(t, UI.Lbl("Auto-lock after inactivity", 0, false));
        UI.Row(t, MakeCombo(
            new[] { "Never", "1 minute", "5 minutes", "15 minutes", "30 minutes" },
            new[] { 0, 1, 5, 15, 30 },
            Store.Config.AutoLockMinutes,
            v => Store.Config.AutoLockMinutes = v));

        UI.Row(t, UI.Lbl("Clear copied passwords", 0, false));
        UI.Row(t, MakeCombo(
            new[] { "Off", "After 15 seconds", "After 30 seconds", "After 60 seconds" },
            new[] { 0, 15, 30, 60 },
            Store.Config.ClipSeconds,
            v => Store.Config.ClipSeconds = v));

        var lockMin = new CheckBox { Text = "Lock when the window is minimized", AutoSize = true, Checked = Store.Config.LockOnMinimize };
        lockMin.CheckedChanged += (_, _) =>
        {
            Store.Config.LockOnMinimize = lockMin.Checked;
            Store.Save();
        };
        UI.Row(t, lockMin);

        UI.Row(t, UI.Btn("Change passwords", (_, _) => ChangePasswords()));
        if (Store.Config.Vaults.Count < 2)
        {
            UI.Row(t, UI.Btn("Add another vault (separate passwords)", (_, _) =>
            {
                AddVault = true;
                Close();
            }));
        }
        UI.Row(t, UI.Btn("About", (_, _) =>
        {
            using (var a = new AboutForm()) a.ShowDialog(this);
        }));
        var close = UI.Btn("Close", null);
        close.DialogResult = DialogResult.Cancel;
        UI.Row(t, close);
        CancelButton = close;
    }

    void ChangeFolder()
    {
        string nf;
        using (var d = new FolderBrowserDialog())
        {
            d.Description = "Choose the new notes folder";
            d.UseDescriptionForTitle = true;
            d.ShowNewFolderButton = true;
            if (d.ShowDialog(this) != DialogResult.OK) return;
            nf = d.SelectedPath;
        }
        if (Store.SamePath(nf, S.Folder))
        {
            UI.Info(this, "That is already your notes folder.");
            return;
        }
        bool move = false;
        bool hasNotes = Store.NoteFiles(S.Folder).Any(x => Store.ReadNote(x) != null);
        if (hasNotes)
        {
            DialogResult r = MessageBox.Show(this,
                "Move your entries to the new folder?\n\nYes = move them\nNo = just start using the new folder\nCancel = keep the current folder",
                "Pocket Notes", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return;
            move = r == DialogResult.Yes;
        }
        int moved, failed;
        Store.ChangeFolder(S, nf, move, out moved, out failed);
        folderLbl.Text = "Notes folder:\n" + S.Folder;
        UI.Info(this, move
            ? "Moved " + moved + " entr" + (moved == 1 ? "y" : "ies") + (failed > 0 ? ", " + failed + " failed." : ".")
            : "Notes folder changed.");
    }

    void ChangePasswords()
    {
        string[] v = UI.Ask(this, "Change passwords",
            "All entries in this notes folder are re-encrypted. Entries stored elsewhere keep their old passwords. Make a backup of the folder first.",
            "Current password 1", "Current password 2",
            "New password 1", "Repeat new password 1",
            "New password 2", "Repeat new password 2");
        if (v == null) return;
        if (v[2].Length < 6 || v[4].Length < 6) { UI.Info(this, "Use at least 6 characters."); return; }
        if (v[2] != v[3] || v[4] != v[5]) { UI.Info(this, "New passwords don't match."); return; }
        if (v[2] == v[4]) { UI.Info(this, "Use two different passwords."); return; }
        ChangeResult r;
        Cursor = Cursors.WaitCursor;
        try { r = Store.ChangePasswords(S, v[0], v[1], v[2], v[4]); }
        finally { Cursor = Cursors.Default; }
        if (r.Status == 1) { UI.Info(this, "Current passwords are wrong."); return; }
        if (r.Status == 2) { UI.Info(this, "That password 1 is already used by another vault. Choose a different one."); return; }
        UI.Info(this, "Passwords changed. Re-encrypted " + r.Done + " entr" + (r.Done == 1 ? "y" : "ies") +
            (r.Failed > 0 ? ", " + r.Failed + " failed" : "") +
            (r.Skipped > 0 ? ", " + r.Skipped + " skipped" : "") + ".");
    }
}
