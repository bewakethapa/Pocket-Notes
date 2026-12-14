using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes;

public class AboutForm : Form
{
    public const string AboutText =
        "Pocket Notes keeps logins, journal entries and notes encrypted on your computer and phone. " +
        "Nothing is sent anywhere: the app has no account and no cloud.\n\n" +
        "PASSWORDS\n" +
        "Password 1 unlocks the app and the entry titles. Password 2 unlocks the entry contents " +
        "and is asked once per session. Neither password is stored anywhere. " +
        "Which entries you see depends on the passwords you enter.\n\n" +
        "ENCRYPTION\n" +
        "AES-256-GCM, which also detects tampering. Keys are derived from your passwords with " +
        "PBKDF2-HMAC-SHA256 (200,000 iterations) and random salts. Every entry uses a fresh random IV.\n\n" +
        "STORAGE\n" +
        "Each entry is a .txt file in the folder you choose: a header with the salts, the encrypted " +
        "title and the encrypted content. Copy the folder to back it up. The files open on any device " +
        "(Windows or Android) that has this app and the same passwords.\n\n" +
        "PROTECTION\n" +
        "Keys exist only in memory while unlocked. The app locks automatically after inactivity and " +
        "can clear the clipboard.\n\n" +
        "LIMITS\n" +
        "Forgotten passwords cannot be recovered. Anyone who knows your passwords can read your entries, " +
        "so keep them private. Version 3.1.";

    public AboutForm()
    {
        Text = "About";
        ClientSize = new Size(520, 560);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var t = UI.Table(true);
        Controls.Add(t);
        UI.Row(t, UI.Lbl("About", 16, true));
        UI.Row(t, UI.Lbl(AboutText, 0, false, 440));
        var bar = new FlowLayoutPanel { AutoSize = true };
        bar.Controls.Add(UI.Btn("Run self-test", (_, _) =>
        {
            Cursor = Cursors.WaitCursor;
            string result;
            try { result = Crypto.SelfTest(); }
            finally { Cursor = Cursors.Default; }
            UI.Info(this, result == null ? "Self-test passed. This app reads and writes the same format as the Android app." : "Self-test FAILED: " + result);
        }));
        var close = UI.Btn("Close", null);
        close.DialogResult = DialogResult.Cancel;
        bar.Controls.Add(close);
        UI.Row(t, bar);
        CancelButton = close;
    }
}
