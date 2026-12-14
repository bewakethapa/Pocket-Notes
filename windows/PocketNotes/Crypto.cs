using System;
using System.Security.Cryptography;
using System.Text;

namespace PocketNotes;

/// <summary>
/// File-format crypto, byte-for-byte the same as the Android app (Crypto.kt):
///   key  = PBKDF2-HMAC-SHA256( UTF-8( NFC(password) ), salt(16 bytes), 200000 iterations, 32 bytes )
///   blob = Base64( IV(12) + AES-256-GCM ciphertext + tag(16) )
/// </summary>
public static class Crypto
{
    public const int Iterations = 200000;

    public static byte[] RandomBytes(int n) { return RandomNumberGenerator.GetBytes(n); }
    public static string B64(byte[] d) { return Convert.ToBase64String(d); }
    public static byte[] UnB64(string s) { return Convert.FromBase64String(s); }

    public static byte[] DeriveKey(string password, byte[] salt)
    {
        string norm;
        try { norm = password.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { norm = password; }
        byte[] pw = new UTF8Encoding(false).GetBytes(norm);
        if (pw.Length == 0) pw = new byte[] { 0 };
        return Rfc2898DeriveBytes.Pbkdf2(pw, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }

    public static string Encrypt(byte[] key, string text)
    {
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] pt = new UTF8Encoding(false).GetBytes(text);
        byte[] ct = new byte[pt.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(iv, pt, ct, tag);
        }
        byte[] all = new byte[12 + ct.Length + 16];
        Buffer.BlockCopy(iv, 0, all, 0, 12);
        Buffer.BlockCopy(ct, 0, all, 12, ct.Length);
        Buffer.BlockCopy(tag, 0, all, 12 + ct.Length, 16);
        return Convert.ToBase64String(all);
    }

    /// <summary>Returns null if the key is wrong or the data was tampered with.</summary>
    public static string Decrypt(byte[] key, string b64)
    {
        try
        {
            byte[] raw = Convert.FromBase64String(b64);
            if (raw.Length < 28) return null;
            byte[] iv = new byte[12];
            byte[] ct = new byte[raw.Length - 28];
            byte[] tag = new byte[16];
            Buffer.BlockCopy(raw, 0, iv, 0, 12);
            Buffer.BlockCopy(raw, 12, ct, 0, ct.Length);
            Buffer.BlockCopy(raw, 12 + ct.Length, tag, 0, 16);
            byte[] pt = new byte[ct.Length];
            using (var aes = new AesGcm(key, 16))
            {
                aes.Decrypt(iv, ct, tag, pt);
            }
            return new UTF8Encoding(false).GetString(pt);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---------- compatibility self-test (same vectors are in the Android app) ----------

    const string V_PW1 = "correct horse battery staple";
    const string V_PW2 = "another password";
    const string V_SALT1 = "000102030405060708090a0b0c0d0e0f";
    const string V_SALT2 = "101112131415161718191a1b1c1d1e1f";
    const string V_SALTU = "202122232425262728292a2b2c2d2e2f";
    const string V_KEY1 = "45fea9d79f583c568d79d99c35c95c34f9603a5fbd4f8dd36adf6453724b79c8";
    const string V_KEY2 = "c37a0665df272e2ef96efb9946b315bc8e20c030902f57096258e2bfc0873f1a";
    const string V_KEYU = "e5ccb792c39a8bbec2129b69c70b1b6fe9adcdd2109a6f21e629491c8a67702e";
    const string V_SAMPLE = "SN1 AAECAwQFBgcICQoLDA0ODw== EBESExQVFhcYGRobHB0eHw==\nZGVmZ2hpamtsbW5v1szUuEwGpYTsHd/V1hTDPgubmPepfFlpXCOHfK4L\neHl6e3x9fn+AgYKDCTHc8JY125NKJhWnhZQJweP3/t0iSK8w2t4OcwsUo2Q=\n";

    static string Hex(byte[] b) { return Convert.ToHexString(b).ToLowerInvariant(); }

    /// <summary>Returns null when everything matches, otherwise a description of what failed.</summary>
    public static string SelfTest()
    {
        try
        {
            byte[] s1 = Convert.FromHexString(V_SALT1);
            byte[] s2 = Convert.FromHexString(V_SALT2);
            byte[] k1 = DeriveKey(V_PW1, s1);
            byte[] k2 = DeriveKey(V_PW2, s2);
            if (Hex(k1) != V_KEY1) return "Key 1 does not match the test vector.";
            if (Hex(k2) != V_KEY2) return "Key 2 does not match the test vector.";

            string nfd = "pa\u0308sswo\u0308rd\u2713";
            byte[] ku = DeriveKey(nfd, Convert.FromHexString(V_SALTU));
            if (Hex(ku) != V_KEYU) return "Unicode password handling does not match.";

            NoteFile nf = NoteFormat.Parse(V_SAMPLE);
            if (nf == null) return "Sample file could not be parsed.";
            if (nf.Salt1 != B64(s1) || nf.Salt2 != B64(s2)) return "Sample file header does not match.";
            if (Decrypt(k1, nf.EncTitle) != "N\u001FSample entry") return "Could not decrypt the sample title.";
            if (Decrypt(k2, nf.EncBody) != "hello w\u00f6rld \u2713") return "Could not decrypt the sample body.";

            string rt = "round trip \u2713";
            if (Decrypt(k1, Encrypt(k1, rt)) != rt) return "Encrypt/decrypt round trip failed.";
            if (Decrypt(k2, nf.EncTitle) != null) return "A wrong key was not rejected.";
            return null;
        }
        catch (Exception ex)
        {
            return "Error: " + ex.Message;
        }
    }
}
