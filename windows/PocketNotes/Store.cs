using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PocketNotes;

/// <summary>
/// One vault in the local settings file. Nothing here is readable without password 1:
/// C1 holds "OK\n" + the notes folder path, encrypted with the key from password 1.
/// C2 holds "OK" encrypted with the key from password 2.
/// </summary>
public class VaultRecord
{
    public string Salt1 { get; set; }
    public string Salt2 { get; set; }
    public string C1 { get; set; }
    public string C2 { get; set; }
}

public class AppConfig
{
    public List<VaultRecord> Vaults { get; set; } = new List<VaultRecord>();
    public int AutoLockMinutes { get; set; } = 5;
    public int ClipSeconds { get; set; } = 30;
    public bool LockOnMinimize { get; set; } = true;
    public string Sort { get; set; } = "new";
}

public class Session
{
    public VaultRecord Record;
    public byte[] Key1;
    public byte[] Key2;
    public string Folder;

    public void Wipe()
    {
        if (Key1 != null) Array.Clear(Key1);
        if (Key2 != null) Array.Clear(Key2);
        Key1 = null;
        Key2 = null;
    }
}

public class Entry
{
    public string Path;
    public NoteFile Nf;
    public string Title;
    public DateTime Modified;
    public bool Foreign;
}

public class ChangeResult
{
    public int Status;   // 0 ok, 1 current passwords wrong, 2 new password 1 used by another vault
    public int Done;
    public int Failed;
    public int Skipped;
}

public static class Store
{
    public static AppConfig Config = new AppConfig();

    static string Dir
    {
        get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PocketNotes"); }
    }

    static string ConfigPath
    {
        get { return System.IO.Path.Combine(Dir, "settings.json"); }
    }

    public static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                AppConfig c = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (c != null)
                {
                    if (c.Vaults == null) c.Vaults = new List<VaultRecord>();
                    Config = c;
                }
            }
        }
        catch (Exception)
        {
            Config = new AppConfig();
        }
    }

    public static void Save()
    {
        Directory.CreateDirectory(Dir);
        string tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, ConfigPath, true);
    }

    // ---------- entry types (stored inside the encrypted title, same as Android) ----------

    public static (char, string) SplitTitle(string raw)
    {
        if (raw.Length >= 2 && raw[1] == '\u001F') return (raw[0], raw.Substring(2));
        return ('N', raw);
    }

    public static string JoinTitle(char type, string title)
    {
        return type.ToString() + "\u001F" + title;
    }

    public static string TypeName(char c)
    {
        if (c == 'L') return "Login";
        if (c == 'J') return "Journal";
        return "Note";
    }

    public static string MakeLoginBody(string u, string p, string n)
    {
        return JsonSerializer.Serialize(new Dictionary<string, string> { { "u", u }, { "p", p }, { "n", n } });
    }

    static string Str(JsonElement root, string name)
    {
        JsonElement v;
        if (root.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String) return v.GetString();
        return "";
    }

    public static bool ParseLogin(string body, out string u, out string p, out string n)
    {
        u = "";
        p = "";
        n = body;
        try
        {
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                u = Str(root, "u");
                p = Str(root, "p");
                n = Str(root, "n");
                return true;
            }
        }
        catch (Exception)
        {
            u = "";
            p = "";
            n = body;
            return false;
        }
    }

    public static string GeneratePassword(int len = 16)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#%^&*-_=+?";
        var sb = new StringBuilder();
        for (int i = 0; i < len; i++) sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        return sb.ToString();
    }

    // ---------- files ----------

    public static bool SamePath(string a, string b)
    {
        try
        {
            string x = System.IO.Path.GetFullPath(a).TrimEnd('\\');
            string y = System.IO.Path.GetFullPath(b).TrimEnd('\\');
            return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string[] NoteFiles(string folder)
    {
        try
        {
            return Directory.GetFiles(folder, "*.txt");
        }
        catch (Exception)
        {
            return new string[0];
        }
    }

    public static NoteFile ReadNote(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 5000000) return null;
            return NoteFormat.Parse(File.ReadAllText(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void WriteText(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, Encoding.ASCII);
        File.Move(tmp, path, true);
    }

    public static string NewNotePath(string folder)
    {
        return System.IO.Path.Combine(folder, Guid.NewGuid().ToString() + ".txt");
    }

    public static NoteFile FindAnyNote(string folder)
    {
        foreach (string f in NoteFiles(folder))
        {
            NoteFile nf = ReadNote(f);
            if (nf != null) return nf;
        }
        return null;
    }

    public static List<Entry> LoadEntries(Session s)
    {
        var res = new List<Entry>();
        foreach (string f in NoteFiles(s.Folder))
        {
            NoteFile nf = ReadNote(f);
            if (nf == null) continue;
            bool own = nf.Salt1 == s.Record.Salt1 && nf.Salt2 == s.Record.Salt2;
            string title;
            if (own)
            {
                string raw = Crypto.Decrypt(s.Key1, nf.EncTitle);
                if (raw == null)
                {
                    title = "(unreadable)";
                }
                else
                {
                    var parts = SplitTitle(raw);
                    title = "[" + TypeName(parts.Item1) + "] " + (string.IsNullOrWhiteSpace(parts.Item2) ? "(untitled)" : parts.Item2);
                }
            }
            else
            {
                title = "(different passwords)";
            }
            res.Add(new Entry { Path = f, Nf = nf, Title = title, Modified = File.GetLastWriteTime(f), Foreign = !own });
        }
        return res;
    }

    /// <summary>Saves an entry. Returns the file path used. 'copied' is true if the original was read-only.</summary>
    public static string SaveEntry(Session s, string path, char type, string title, string body, out bool copied)
    {
        copied = false;
        string content = NoteFormat.Build(
            s.Record.Salt1, s.Record.Salt2,
            Crypto.Encrypt(s.Key1, JoinTitle(type, title)),
            Crypto.Encrypt(s.Key2, body));
        if (path == null) path = NewNotePath(s.Folder);
        try
        {
            WriteText(path, content);
        }
        catch (Exception)
        {
            string copy = NewNotePath(s.Folder);
            WriteText(copy, content);
            path = copy;
            copied = true;
        }
        return path;
    }

    /// <summary>Stores an already-decrypted entry (raw title incl. type marker) into this vault.</summary>
    public static void ImportRaw(Session s, string rawTitle, string rawBody)
    {
        string content = NoteFormat.Build(
            s.Record.Salt1, s.Record.Salt2,
            Crypto.Encrypt(s.Key1, rawTitle),
            Crypto.Encrypt(s.Key2, rawBody));
        WriteText(NewNotePath(s.Folder), content);
    }

    // ---------- vaults ----------

    /// <summary>Tries every vault with this password 1. Always tries all, so timing reveals nothing.</summary>
    public static Session TryUnlock(string pw)
    {
        Session found = null;
        foreach (VaultRecord r in Config.Vaults)
        {
            byte[] k1 = Crypto.DeriveKey(pw, Crypto.UnB64(r.Salt1));
            string plain = Crypto.Decrypt(k1, r.C1);
            if (found == null && plain != null && plain.StartsWith("OK\n"))
            {
                found = new Session { Record = r, Key1 = k1, Folder = plain.Substring(3) };
            }
        }
        return found;
    }

    public static byte[] TryKey2(Session s, string pw2)
    {
        byte[] k = Crypto.DeriveKey(pw2, Crypto.UnB64(s.Record.Salt2));
        return Crypto.Decrypt(k, s.Record.C2) == "OK" ? k : null;
    }

    /// <summary>True if pw1 is already the password 1 of a vault other than 'except'.</summary>
    public static bool Collides(string pw1, VaultRecord except)
    {
        bool hit = false;
        foreach (VaultRecord r in Config.Vaults)
        {
            if (object.ReferenceEquals(r, except)) continue;
            byte[] k = Crypto.DeriveKey(pw1, Crypto.UnB64(r.Salt1));
            string plain = Crypto.Decrypt(k, r.C1);
            if (plain != null && plain.StartsWith("OK\n")) hit = true;
        }
        return hit;
    }

    static Session AddRecord(string folder, string salt1, string salt2, byte[] k1, byte[] k2)
    {
        var r = new VaultRecord
        {
            Salt1 = salt1,
            Salt2 = salt2,
            C1 = Crypto.Encrypt(k1, "OK\n" + folder),
            C2 = Crypto.Encrypt(k2, "OK")
        };
        Config.Vaults.Add(r);
        Save();
        return new Session { Record = r, Key1 = k1, Key2 = k2, Folder = folder };
    }

    /// <summary>Creates a brand-new vault. Returns null if password 1 clashes with another vault.</summary>
    public static Session CreateVault(string folder, string p1, string p2, bool adding)
    {
        if (adding && Collides(p1, null)) return null;
        byte[] s1 = Crypto.RandomBytes(16);
        byte[] s2 = Crypto.RandomBytes(16);
        byte[] k1 = Crypto.DeriveKey(p1, s1);
        byte[] k2 = Crypto.DeriveKey(p2, s2);
        return AddRecord(folder, Crypto.B64(s1), Crypto.B64(s2), k1, k2);
    }

    /// <summary>Registers an existing folder of entries (e.g. made on the phone) using its passwords.</summary>
    public static Session RestoreVault(string folder, NoteFile nf, string p1, string p2, bool adding, out string error)
    {
        error = null;
        byte[] k1 = Crypto.DeriveKey(p1, Crypto.UnB64(nf.Salt1));
        byte[] k2 = Crypto.DeriveKey(p2, Crypto.UnB64(nf.Salt2));
        if (Crypto.Decrypt(k1, nf.EncTitle) == null || Crypto.Decrypt(k2, nf.EncBody) == null)
        {
            error = "Wrong passwords.";
            return null;
        }
        if (adding && Collides(p1, null))
        {
            error = "That password 1 is already used by another vault.";
            return null;
        }
        return AddRecord(folder, nf.Salt1, nf.Salt2, k1, k2);
    }

    public static void ChangeFolder(Session s, string newFolder, bool move, out int moved, out int failed)
    {
        moved = 0;
        failed = 0;
        if (move)
        {
            foreach (string f in NoteFiles(s.Folder))
            {
                if (ReadNote(f) == null) continue;
                try
                {
                    string dst = System.IO.Path.Combine(newFolder, System.IO.Path.GetFileName(f));
                    if (File.Exists(dst)) dst = NewNotePath(newFolder);
                    File.Copy(f, dst);
                    File.Delete(f);
                    moved++;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
        }
        s.Folder = newFolder;
        s.Record.C1 = Crypto.Encrypt(s.Key1, "OK\n" + newFolder);
        Save();
    }

    public static ChangeResult ChangePasswords(Session s, string cp1, string cp2, string np1, string np2)
    {
        var res = new ChangeResult();
        byte[] ok1 = Crypto.DeriveKey(cp1, Crypto.UnB64(s.Record.Salt1));
        byte[] ok2 = Crypto.DeriveKey(cp2, Crypto.UnB64(s.Record.Salt2));
        string c1 = Crypto.Decrypt(ok1, s.Record.C1);
        if (c1 == null || !c1.StartsWith("OK\n") || Crypto.Decrypt(ok2, s.Record.C2) != "OK")
        {
            res.Status = 1;
            return res;
        }
        if (Collides(np1, s.Record))
        {
            res.Status = 2;
            return res;
        }
        byte[] ns1 = Crypto.RandomBytes(16);
        byte[] ns2 = Crypto.RandomBytes(16);
        byte[] nk1 = Crypto.DeriveKey(np1, ns1);
        byte[] nk2 = Crypto.DeriveKey(np2, ns2);
        string b1 = Crypto.B64(ns1);
        string b2 = Crypto.B64(ns2);
        foreach (string f in NoteFiles(s.Folder))
        {
            NoteFile nf = ReadNote(f);
            if (nf == null) continue;
            if (nf.Salt1 != s.Record.Salt1 || nf.Salt2 != s.Record.Salt2)
            {
                res.Skipped++;
                continue;
            }
            string t = Crypto.Decrypt(ok1, nf.EncTitle);
            string b = Crypto.Decrypt(ok2, nf.EncBody);
            if (t == null || b == null)
            {
                res.Failed++;
                continue;
            }
            try
            {
                WriteText(f, NoteFormat.Build(b1, b2, Crypto.Encrypt(nk1, t), Crypto.Encrypt(nk2, b)));
                res.Done++;
            }
            catch (Exception)
            {
                res.Failed++;
            }
        }
        s.Record.Salt1 = b1;
        s.Record.Salt2 = b2;
        s.Record.C1 = Crypto.Encrypt(nk1, "OK\n" + s.Folder);
        s.Record.C2 = Crypto.Encrypt(nk2, "OK");
        Save();
        s.Key1 = nk1;
        s.Key2 = nk2;
        return res;
    }
}
