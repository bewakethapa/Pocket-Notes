using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes;

/// <summary>Tracks the last keyboard/mouse activity, used for the inactivity auto-lock.</summary>
public class ActivityFilter : IMessageFilter
{
    public static DateTime Last = DateTime.Now;

    public bool PreFilterMessage(ref Message m)
    {
        // WM_KEYDOWN, WM_MOUSEMOVE, WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MOUSEWHEEL
        if (m.Msg == 0x0100 || m.Msg == 0x0200 || m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x020A)
        {
            Last = DateTime.Now;
        }
        return false;
    }
}

public class MainForm : Form
{
    public static bool Locking;

    Session S;                       // null while locked
    readonly Panel host = new Panel();
    ListBox lb;
    TextBox search;
    Label status;
    Button bSort;
    List<Entry> all = new List<Entry>();
    List<Entry> shown = new List<Entry>();
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();

    public MainForm()
    {
        Text = "Pocket Notes";
        ClientSize = new Size(580, 700);
        MinimumSize = new Size(500, 520);
        StartPosition = FormStartPosition.CenterScreen;
        host.Dock = DockStyle.Fill;
        Controls.Add(host);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

        Store.Load();
        Application.AddMessageFilter(new ActivityFilter());
        tick.Interval = 1000;
        tick.Tick += OnTick;
        tick.Start();

        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && Store.Config.LockOnMinimize && S != null) LockNow();
        };
        FormClosing += (_, _) => ClipGuard.ClearNow();
        Shown += (_, _) => ShowLock();
    }

    // ---------- helpers ----------

    TableLayoutPanel NewScreen()
    {
        foreach (Control c in host.Controls.Cast<Control>().ToList())
        {
            host.Controls.Remove(c);
            c.Dispose();
        }
        lb = null;
        var t = UI.Table(true);
        host.Controls.Add(t);
        return t;
    }

    string PickFolder(string description)
    {
        using (var d = new FolderBrowserDialog())
        {
            d.Description = description;
            d.UseDescriptionForTitle = true;
            d.ShowNewFolderButton = true;
            return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
        }
    }

    void OnTick(object sender, EventArgs args)
    {
        ClipGuard.Tick();
        if (S != null)
        {
            int minutes = Store.Config.AutoLockMinutes;
            if (minutes > 0 && (DateTime.Now - ActivityFilter.Last).TotalMinutes >= minutes) LockNow();
        }
    }

    public void LockNow()
    {
        if (S == null) return;
        Locking = true;
        try
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().Where(x => x != this).ToList()) f.Close();
        }
        finally
        {
            Locking = false;
        }
        S.Wipe();
        S = null;
        all = new List<Entry>();
        shown = new List<Entry>();
        ShowLock();
    }

    // ---------- lock / setup / restore ----------

    void ShowLock()
    {
        if (Store.Config.Vaults.Count == 0)
        {
            StartNewVault(false);
            return;
        }
        var t = NewScreen();
        UI.Row(t, UI.Lbl("Pocket Notes", 20, true));
        var pw = new PwBox();
        UI.Row(t, pw);
        Button unlock = null;
        unlock = UI.Btn("Unlock", (_, _) =>
        {
            Session found;
            Cursor = Cursors.WaitCursor;
            try { found = Store.TryUnlock(pw.Text); }
            finally { Cursor = Cursors.Default; }
            if (found == null)
            {
                UI.Info(this, "Wrong password.");
                pw.Text = "";
                pw.Box.Focus();
                return;
            }
            S = found;
            AfterUnlock();
        });
        pw.EnterPressed += (_, _) => unlock.PerformClick();
        UI.Row(t, unlock);
        BeginInvoke(new Action(() => pw.Box.Focus()));
    }

    void AfterUnlock()
    {
        ActivityFilter.Last = DateTime.Now;
        if (!Directory.Exists(S.Folder))
        {
            UI.Info(this, "Your notes folder could not be found. Please choose it again.");
            string f = PickFolder("Choose your notes folder");
            if (f == null)
            {
                LockNow();
                return;
            }
            int moved, failed;
            Store.ChangeFolder(S, f, false, out moved, out failed);
        }
        ShowList();
    }

    void StartNewVault(bool adding)
    {
        var t = NewScreen();
        UI.Row(t, UI.Lbl(adding ? "Choose a folder for the new vault" : "Choose a folder for your notes", 16, true));
        UI.Row(t, UI.Lbl(
            "Pick (or create) a folder, for example Documents\\Notes. Your encrypted entries are saved there as .txt files. " +
            "If you keep this folder in sync with your phone (for example with Syncthing), both devices see the same entries. " +
            "You can change the folder later in Settings.", 0, false));
        UI.Row(t, UI.Btn("Choose folder", (_, _) =>
        {
            string f = PickFolder(adding ? "Folder for the new vault" : "Folder for your notes");
            if (f == null) return;
            if (adding && S != null && Store.SamePath(f, S.Folder))
            {
                UI.Info(this, "Another vault already uses that folder. Choose a different one.");
                return;
            }
            NoteFile nf = Store.FindAnyNote(f);
            if (nf != null) ShowRestore(f, nf, adding);
            else ShowCreate(f, adding);
        }));
        if (adding) UI.Row(t, UI.Btn("Cancel", (_, _) => ShowList()));
    }

    void ShowCreate(string folder, bool adding)
    {
        var t = NewScreen();
        UI.Row(t, UI.Lbl(adding ? "Passwords for the new vault" : "Create your passwords", 16, true));
        UI.Row(t, UI.Lbl(
            "Password 1 unlocks the app and the entry titles.\n" +
            "Password 2 encrypts the entry contents.\n" +
            "If you forget them, your data can NOT be recovered.", 0, false));
        PwBox a1 = UI.PwRow(t, "Password 1");
        PwBox a1b = UI.PwRow(t, "Repeat password 1");
        PwBox a2 = UI.PwRow(t, "Password 2");
        PwBox a2b = UI.PwRow(t, "Repeat password 2");
        var bar = new FlowLayoutPanel { AutoSize = true };
        bar.Controls.Add(UI.Btn("Create", (_, _) =>
        {
            string p1 = a1.Text;
            string p2 = a2.Text;
            if (p1.Length < 6 || p2.Length < 6) { UI.Info(this, "Use at least 6 characters."); return; }
            if (p1 != a1b.Text || p2 != a2b.Text) { UI.Info(this, "Passwords don't match."); return; }
            if (p1 == p2) { UI.Info(this, "Use two different passwords."); return; }
            Session ns;
            Cursor = Cursors.WaitCursor;
            try { ns = Store.CreateVault(folder, p1, p2, adding); }
            finally { Cursor = Cursors.Default; }
            if (ns == null)
            {
                UI.Info(this, "That password 1 is already used by another vault. Choose a different one.");
                return;
            }
            FinishSetup(ns, adding);
        }));
        if (adding) bar.Controls.Add(UI.Btn("Cancel", (_, _) => ShowList()));
        UI.Row(t, bar);
    }

    void ShowRestore(string folder, NoteFile nf, bool adding)
    {
        var t = NewScreen();
        UI.Row(t, UI.Lbl("Entries found in this folder", 16, true));
        UI.Row(t, UI.Lbl("Enter your existing passwords to unlock them.", 0, false));
        PwBox p1 = UI.PwRow(t, "Password 1");
        PwBox p2 = UI.PwRow(t, "Password 2");
        var bar = new FlowLayoutPanel { AutoSize = true };
        bar.Controls.Add(UI.Btn("Unlock", (_, _) =>
        {
            Session ns;
            string error;
            Cursor = Cursors.WaitCursor;
            try { ns = Store.RestoreVault(folder, nf, p1.Text, p2.Text, adding, out error); }
            finally { Cursor = Cursors.Default; }
            if (ns == null)
            {
                UI.Info(this, error ?? "Could not unlock.");
                return;
            }
            FinishSetup(ns, adding);
        }));
        bar.Controls.Add(UI.Btn("Create new passwords instead", (_, _) => ShowCreate(folder, adding)));
        if (adding) bar.Controls.Add(UI.Btn("Cancel", (_, _) => ShowList()));
        UI.Row(t, bar);
    }

    void FinishSetup(Session ns, bool adding)
    {
        if (adding)
        {
            ns.Wipe();
            UI.Info(this, "Vault added. Lock the app and unlock with its own passwords.");
            ShowList();
        }
        else
        {
            S = ns;
            AfterUnlock();
        }
    }

    // ---------- password 2 ----------

    void EnsureKey2(Action next)
    {
        if (S == null) return;
        if (S.Key2 != null)
        {
            next();
            return;
        }
        string[] v = UI.Ask(this, "Enter password 2", null, "Password 2");
        if (v == null || S == null) return;
        byte[] k;
        Cursor = Cursors.WaitCursor;
        try { k = Store.TryKey2(S, v[0]); }
        finally { Cursor = Cursors.Default; }
        if (k == null)
        {
            UI.Info(this, "Wrong password 2.");
            return;
        }
        S.Key2 = k;
        next();
    }

    // ---------- entry list ----------

    void ShowList()
    {
        if (S == null)
        {
            ShowLock();
            return;
        }
        var t = NewScreen();
        t.AutoScroll = false;
        UI.Row(t, UI.Lbl("My entries", 16, true));

        var bar = new FlowLayoutPanel { AutoSize = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Login (website / app)", null, (_, _) => NewEntry('L'));
        menu.Items.Add("Journal entry", null, (_, _) => NewEntry('J'));
        menu.Items.Add("Note", null, (_, _) => NewEntry('N'));
        Button bNew = null;
        bNew = UI.Btn("New \u25BE", (_, _) => menu.Show(bNew, new Point(0, bNew.Height)));
        bar.Controls.Add(bNew);
        bar.Controls.Add(UI.Btn("Open file", (_, _) => OpenFileDialogFlow()));
        bSort = UI.Btn(Store.Config.Sort == "title" ? "Sort: A-Z" : "Sort: Newest", (_, _) =>
        {
            Store.Config.Sort = Store.Config.Sort == "title" ? "new" : "title";
            Store.Save();
            bSort.Text = Store.Config.Sort == "title" ? "Sort: A-Z" : "Sort: Newest";
            RefreshList();
        });
        bar.Controls.Add(bSort);
        bar.Controls.Add(UI.Btn("Settings", (_, _) => OpenSettings()));
        bar.Controls.Add(UI.Btn("Lock", (_, _) => LockNow()));
        UI.Row(t, bar);

        search = new TextBox { PlaceholderText = "Search titles" };
        search.TextChanged += (_, _) => RefreshList();
        UI.Row(t, search);

        status = UI.Lbl("", 0, false);
        UI.Row(t, status);

        lb = new ListBox { IntegralHeight = false, HorizontalScrollbar = true };
        lb.DoubleClick += (_, _) => OpenSelected();
        lb.KeyDown += (_, ev) =>
        {
            if (ev.KeyCode == Keys.Enter) { ev.SuppressKeyPress = true; OpenSelected(); }
            else if (ev.KeyCode == Keys.Delete) DeleteSelected();
        };
        var cm = new ContextMenuStrip();
        cm.Items.Add("Open", null, (_, _) => OpenSelected());
        cm.Items.Add("Delete", null, (_, _) => DeleteSelected());
        lb.ContextMenuStrip = cm;
        UI.FillRow(t, lb);

        ReloadList();
    }

    void ReloadList()
    {
        if (S == null || lb == null) return;
        all = Store.LoadEntries(S);
        RefreshList();
    }

    void RefreshList()
    {
        if (lb == null || search == null) return;
        string q = search.Text.Trim().ToLowerInvariant();
        IEnumerable<Entry> l = all.Where(x => q.Length == 0 || x.Title.ToLowerInvariant().Contains(q));
        if (Store.Config.Sort == "title") l = l.OrderBy(x => x.Title.ToLowerInvariant());
        else l = l.OrderByDescending(x => x.Modified);
        shown = l.ToList();
        lb.BeginUpdate();
        lb.Items.Clear();
        foreach (Entry en in shown) lb.Items.Add(en.Title);
        lb.EndUpdate();
        status.Text = shown.Count + (shown.Count == 1 ? " entry" : " entries") +
                      ". Double-click to open, press Delete to remove.";
    }

    Entry Selected()
    {
        if (lb == null || lb.SelectedIndex < 0 || lb.SelectedIndex >= shown.Count) return null;
        return shown[lb.SelectedIndex];
    }

    void OpenSelected()
    {
        Entry en = Selected();
        if (en == null || S == null) return;
        if (en.Foreign) AskForeign(en.Nf);
        else EnsureKey2(() => OpenOwn(en.Path, en.Nf));
    }

    void DeleteSelected()
    {
        Entry en = Selected();
        if (en == null) return;
        if (!UI.Confirm(this, "Delete this entry?\n\n" + en.Title)) return;
        try { File.Delete(en.Path); }
        catch (Exception) { UI.Info(this, "Could not delete the file."); }
        ReloadList();
    }

    void NewEntry(char type)
    {
        EnsureKey2(() => OpenEditor(null, type, type == 'J' ? DateTime.Now.ToString("ddd, d MMM yyyy") : "", ""));
    }

    void OpenEditor(string path, char type, string title, string body)
    {
        if (S == null) return;
        using (var f = new EditorForm(S, path, type, title, body))
        {
            f.ShowDialog(this);
        }
        ReloadList();
    }

    void OpenOwn(string path, NoteFile nf)
    {
        if (S == null || S.Key2 == null) return;
        string raw = Crypto.Decrypt(S.Key1, nf.EncTitle);
        string body = Crypto.Decrypt(S.Key2, nf.EncBody);
        if (raw == null || body == null)
        {
            UI.Info(this, "Could not decrypt this entry.");
            return;
        }
        var parts = Store.SplitTitle(raw);
        OpenEditor(path, parts.Item1, parts.Item2, body);
    }

    void OpenFileDialogFlow()
    {
        if (S == null) return;
        string path;
        using (var d = new OpenFileDialog())
        {
            d.Title = "Open an entry file";
            d.Filter = "Entry files (*.txt)|*.txt|All files (*.*)|*.*";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            path = d.FileName;
        }
        NoteFile nf = Store.ReadNote(path);
        if (nf == null)
        {
            UI.Info(this, "This is not an entry file made by this app.");
            return;
        }
        if (S == null) return;
        if (nf.Salt1 == S.Record.Salt1 && nf.Salt2 == S.Record.Salt2) EnsureKey2(() => OpenOwn(path, nf));
        else AskForeign(nf);
    }

    /// <summary>An entry encrypted with a different set of passwords: ask for them, show read-only.</summary>
    void AskForeign(NoteFile nf)
    {
        string[] v = UI.Ask(this, "Open entry", "This entry uses a different set of passwords.",
            "Password 1 of this entry", "Password 2 of this entry");
        if (v == null || S == null) return;
        string t, b;
        Cursor = Cursors.WaitCursor;
        try
        {
            byte[] k1 = Crypto.DeriveKey(v[0], Crypto.UnB64(nf.Salt1));
            byte[] k2 = Crypto.DeriveKey(v[1], Crypto.UnB64(nf.Salt2));
            t = Crypto.Decrypt(k1, nf.EncTitle);
            b = Crypto.Decrypt(k2, nf.EncBody);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
        if (t == null || b == null)
        {
            UI.Info(this, "Wrong passwords.");
            return;
        }
        bool import;
        using (var vf = new ViewerForm(t, b))
        {
            import = vf.ShowDialog(this) == DialogResult.OK;
        }
        if (import)
        {
            EnsureKey2(() =>
            {
                Store.ImportRaw(S, t, b);
                UI.Info(this, "Imported.");
                ReloadList();
            });
        }
    }

    void OpenSettings()
    {
        if (S == null) return;
        bool add;
        using (var f = new SettingsForm(S))
        {
            f.ShowDialog(this);
            add = f.AddVault;
        }
        if (S == null) return;
        if (add) StartNewVault(true);
        else ShowList();
    }
}
