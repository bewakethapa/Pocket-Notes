using System;

namespace PocketNotes;

/// <summary>
/// A note file is plain ASCII text with 3 lines (identical to the Android app):
///   SN1 &lt;salt1&gt; &lt;salt2&gt;   (Base64 salts, not secret)
///   &lt;encrypted title&gt;          (key from password 1)
///   &lt;encrypted body&gt;           (key from password 2)
/// </summary>
public class NoteFile
{
    public string Salt1;
    public string Salt2;
    public string EncTitle;
    public string EncBody;
}

public static class NoteFormat
{
    public static NoteFile Parse(string text)
    {
        if (text == null) return null;
        string[] lines = text.Split('\n');
        if (lines.Length < 3) return null;
        string[] header = lines[0].Trim().Split(' ');
        if (header.Length != 3 || header[0] != "SN1") return null;
        return new NoteFile
        {
            Salt1 = header[1],
            Salt2 = header[2],
            EncTitle = lines[1].Trim(),
            EncBody = lines[2].Trim()
        };
    }

    public static string Build(string salt1, string salt2, string encTitle, string encBody)
    {
        return "SN1 " + salt1 + " " + salt2 + "\n" + encTitle + "\n" + encBody + "\n";
    }
}
