package com.example.securenotes

import android.util.Base64
import java.security.SecureRandom
import java.text.Normalizer
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Shared file-format crypto. The Windows version (Crypto.cs) must behave byte-for-byte the same:
 *   key  = PBKDF2-HMAC-SHA256( UTF-8( NFC(password) ), salt(16 bytes), 200000 iterations, 32 bytes )
 *   blob = Base64( IV(12) + AES-256-GCM ciphertext + tag(16) )
 */
object Crypto {
    private const val ITERATIONS = 200_000
    private val rnd = SecureRandom()

    fun randomBytes(n: Int): ByteArray = ByteArray(n).also { rnd.nextBytes(it) }

    fun b64(data: ByteArray): String = Base64.encodeToString(data, Base64.NO_WRAP)
    fun unb64(s: String): ByteArray = Base64.decode(s, Base64.NO_WRAP)

    /** PBKDF2-HMAC-SHA256 written out explicitly so the byte handling is identical on every platform. */
    private fun pbkdf2(pw: ByteArray, salt: ByteArray, iterations: Int): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(pw, "HmacSHA256"))
        mac.update(salt)
        mac.update(byteArrayOf(0, 0, 0, 1))
        var u = mac.doFinal()
        val t = u.copyOf()
        for (i in 1 until iterations) {
            u = mac.doFinal(u)
            for (j in t.indices) t[j] = (t[j].toInt() xor u[j].toInt()).toByte()
        }
        return t
    }

    /** Turns a password + salt into a 256-bit AES key. */
    fun deriveKey(password: CharArray, salt: ByteArray): SecretKey {
        val norm = Normalizer.normalize(String(password), Normalizer.Form.NFC)
        var pw = norm.toByteArray(Charsets.UTF_8)
        if (pw.isEmpty()) pw = byteArrayOf(0)
        return SecretKeySpec(pbkdf2(pw, salt, ITERATIONS), "AES")
    }

    /** AES-256-GCM. Output = Base64( 12-byte IV + ciphertext + auth tag ). */
    fun encrypt(key: SecretKey, text: String): String {
        val iv = randomBytes(12)
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv))
        val ct = c.doFinal(text.toByteArray(Charsets.UTF_8))
        return b64(iv + ct)
    }

    /** Returns null if the key is wrong or data was tampered with. */
    fun decrypt(key: SecretKey, data: String): String? {
        return try {
            val raw = unb64(data)
            val iv = raw.copyOfRange(0, 12)
            val ct = raw.copyOfRange(12, raw.size)
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
            String(c.doFinal(ct), Charsets.UTF_8)
        } catch (e: Exception) {
            null
        }
    }

    // ---------- compatibility self-test (same vectors are in the Windows app) ----------

    private const val V_PW1 = "correct horse battery staple"
    private const val V_PW2 = "another password"
    private const val V_SALT1 = "000102030405060708090a0b0c0d0e0f"
    private const val V_SALT2 = "101112131415161718191a1b1c1d1e1f"
    private const val V_SALTU = "202122232425262728292a2b2c2d2e2f"
    private const val V_KEY1 = "45fea9d79f583c568d79d99c35c95c34f9603a5fbd4f8dd36adf6453724b79c8"
    private const val V_KEY2 = "c37a0665df272e2ef96efb9946b315bc8e20c030902f57096258e2bfc0873f1a"
    private const val V_KEYU = "e5ccb792c39a8bbec2129b69c70b1b6fe9adcdd2109a6f21e629491c8a67702e"
    private const val V_SAMPLE = "SN1 AAECAwQFBgcICQoLDA0ODw== EBESExQVFhcYGRobHB0eHw==\nZGVmZ2hpamtsbW5v1szUuEwGpYTsHd/V1hTDPgubmPepfFlpXCOHfK4L\neHl6e3x9fn+AgYKDCTHc8JY125NKJhWnhZQJweP3/t0iSK8w2t4OcwsUo2Q=\n"

    private fun hex(s: String) = ByteArray(s.length / 2) { s.substring(2 * it, 2 * it + 2).toInt(16).toByte() }
    private fun toHex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }

    fun selfTest(): Boolean {
        return try {
            val s1 = hex(V_SALT1)
            val s2 = hex(V_SALT2)
            val k1 = deriveKey(V_PW1.toCharArray(), s1)
            val k2 = deriveKey(V_PW2.toCharArray(), s2)
            val nfd = Normalizer.normalize("p\u00e4ssw\u00f6rd\u2713", Normalizer.Form.NFD)
            val ku = deriveKey(nfd.toCharArray(), hex(V_SALTU))
            val nf = NoteFormat.parse(V_SAMPLE)
            val rt = "round trip \u2713"
            nf != null &&
                toHex(k1.encoded) == V_KEY1 &&
                toHex(k2.encoded) == V_KEY2 &&
                toHex(ku.encoded) == V_KEYU &&
                nf.salt1 == b64(s1) && nf.salt2 == b64(s2) &&
                decrypt(k1, nf.encTitle) == "N\u001FSample entry" &&
                decrypt(k2, nf.encBody) == "hello w\u00f6rld \u2713" &&
                decrypt(k1, encrypt(k1, rt)) == rt
        } catch (e: Exception) {
            false
        }
    }
}
