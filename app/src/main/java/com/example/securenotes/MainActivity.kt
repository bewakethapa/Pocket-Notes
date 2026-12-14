package com.example.securenotes

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PersistableBundle
import android.os.SystemClock
import android.provider.DocumentsContract
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.KeyProperties
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.appcompat.content.res.AppCompatResources
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.documentfile.provider.DocumentFile
import org.json.JSONObject
import java.io.IOException
import java.security.KeyStore
import java.security.SecureRandom
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

class MainActivity : AppCompatActivity() {

    // ---------- types ----------

    private class SetupResult(
        val salt1: String, val salt2: String,
        val check1: String, val check2: String,
        val k1: SecretKey, val k2: SecretKey
    )

    private class Entry(
        val uri: Uri,
        val nf: NoteFile,
        val title: String,
        val modified: Long,
        val foreign: Boolean
    )

    /** status: 0 = ok, 1 = current passwords wrong, 2 = new password 1 already used by another vault */
    private class ChangeResult(
        val status: Int,
        val salt1: String = "", val salt2: String = "",
        val check1: String = "", val check2: String = "",
        val k1: SecretKey? = null, val k2: SecretKey? = null,
        val done: Int = 0, val failed: Int = 0, val skipped: Int = 0
    )

    /** Same as the normal "open document" picker, but asks for write access too. */
    private class OpenAnyDoc : ActivityResultContracts.OpenDocument() {
        override fun createIntent(context: Context, input: Array<String>): Intent {
            return super.createIntent(context, input).addFlags(
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            )
        }
    }

    // ---------- state ----------

    private lateinit var gp: SharedPreferences      // app-wide settings
    private lateinit var prefs: SharedPreferences   // the active (unlocked) vault
    private var vault = ""
    private lateinit var clipboard: ClipboardManager
    private val handler = Handler(Looper.getMainLooper())

    private var key1: SecretKey? = null   // from password 1: titles
    private var key2: SecretKey? = null   // from password 2: contents

    private var screen = ""
    private val inEditor: Boolean get() = screen == "editor"
    private var target: Uri? = null
    private var editType = 'N'
    private var initialTitle = ""
    private var titleEdit: EditText? = null
    private var bodyEdit: EditText? = null
    private var userEdit: EditText? = null
    private var passEdit: EditText? = null

    private var suppressLock = false
    private var stopTime = 0L
    private var pendingUri: Uri? = null
    private var allEntries: List<Entry> = emptyList()
    private var query = ""
    private var copiedText: String? = null
    private var folderCallback: ((Uri?) -> Unit)? = null

    private val lockLabels = arrayOf("Immediately", "After 1 minute", "After 5 minutes", "After 15 minutes")
    private val lockValues = intArrayOf(0, 60, 300, 900)
    private val clipLabels = arrayOf("Off", "After 15 seconds", "After 30 seconds", "After 60 seconds")
    private val clipValues = intArrayOf(0, 15, 30, 60)

    private val BIO_ALIAS = "dn_bio_key"

    private val folderLauncher =
        registerForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
            suppressLock = false
            val cb = folderCallback
            folderCallback = null
            cb?.invoke(uri)
        }

    private val openDocLauncher = registerForActivityResult(OpenAnyDoc()) { uri ->
        suppressLock = false
        if (uri != null) handleOpenUri(uri)
    }

    private val clearClip = Runnable {
        try {
            val cur = clipboard.primaryClip?.getItemAt(0)?.text?.toString()
            if (cur == null || cur == copiedText) {
                clipboard.setPrimaryClip(ClipData.newPlainText("", ""))
            }
        } catch (e: Exception) {
        }
    }

    private val clipListener = ClipboardManager.OnPrimaryClipChangedListener {
        val secs = gp.getInt("clip_s", 30)
        if (secs > 0 && inEditor) {
            copiedText = try {
                clipboard.primaryClip?.getItemAt(0)?.text?.toString()
            } catch (e: Exception) {
                null
            }
            handler.removeCallbacks(clearClip)
            handler.postDelayed(clearClip, secs * 1000L)
        }
    }

    // ---------- lifecycle ----------

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.setFlags(WindowManager.LayoutParams.FLAG_SECURE, WindowManager.LayoutParams.FLAG_SECURE)
        gp = getSharedPreferences("app", Context.MODE_PRIVATE)
        prefs = vp("v1")
        clipboard = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        clipboard.addPrimaryClipChangedListener(clipListener)

        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                when (screen) {
                    "editor" -> {
                        saveCurrent()
                        showList()
                    }
                    "settings", "viewer" -> showList()
                    "about", "addvault" -> showSettings()
                    else -> finish()
                }
            }
        })

        if (intent?.action == Intent.ACTION_VIEW) {
            intent.data?.let { pendingUri = it }
        }
        showLock()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.action == Intent.ACTION_VIEW) {
            intent.data?.let { handleOpenUri(it) }
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        try {
            clipboard.removePrimaryClipChangedListener(clipListener)
        } catch (e: Exception) {
        }
    }

    override fun onStop() {
        super.onStop()
        if (isFinishing || isChangingConfigurations) return
        if (inEditor) saveCurrent()
        if (suppressLock) return
        stopTime = SystemClock.elapsedRealtime()
        if (gp.getInt("autolock_s", 0) == 0) lockNow()
    }

    override fun onStart() {
        super.onStart()
        val limit = gp.getInt("autolock_s", 0)
        if (key1 != null && stopTime != 0L && limit > 0) {
            if (SystemClock.elapsedRealtime() - stopTime >= limit * 1000L) lockNow()
        }
        stopTime = 0L
    }

    private fun lockNow() {
        key1 = null
        key2 = null
        titleEdit = null
        bodyEdit = null
        userEdit = null
        passEdit = null
        target = null
        allEntries = emptyList()
        showLock()
    }

    // ---------- small helpers ----------

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_SHORT).show()

    private fun column(): LinearLayout = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(20), dp(24), dp(20), dp(20))
    }

    private fun label(text: String, size: Float = 16f) = TextView(this).apply {
        this.text = text
        textSize = size
        setPadding(0, dp(8), 0, dp(8))
    }

    /** Password box with an eye icon on the right: tap it to show/hide what you typed. */
    private fun pwField(hint: String): EditText {
        val et = EditText(this)
        et.hint = hint
        setPwVisible(et, false)
        et.setOnTouchListener { v, ev ->
            if (ev.action == MotionEvent.ACTION_UP && ev.x >= v.width - dp(48)) {
                setPwVisible(et, (et.tag as? Boolean) != true)
                true
            } else {
                false
            }
        }
        return et
    }

    private fun setPwVisible(et: EditText, visible: Boolean) {
        val sel = et.selectionEnd
        et.tag = visible
        et.inputType = if (visible) {
            InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
        } else {
            InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val d = AppCompatResources.getDrawable(this, if (visible) R.drawable.ic_eye_off else R.drawable.ic_eye)
        et.setCompoundDrawablesWithIntrinsicBounds(null, null, d, null)
        if (sel >= 0) et.setSelection(minOf(sel, et.text.length))
    }

    private fun button(text: String, action: () -> Unit): Button = Button(this).apply {
        this.text = text
        setOnClickListener { action() }
    }

    private fun weight() = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)

    private fun scrollable(v: View) {
        setContentView(ScrollView(this).apply { addView(v) })
    }

    private fun <T> async(work: () -> T, done: (T) -> Unit) {
        Thread {
            val r = work()
            runOnUiThread { done(r) }
        }.start()
    }

    private fun generatePassword(len: Int = 16): String {
        val chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#%^&*-_=+?"
        val rnd = SecureRandom()
        return String(CharArray(len) { chars[rnd.nextInt(chars.length)] })
    }

    private fun copySensitive(text: String) {
        if (text.isEmpty()) {
            toast("Nothing to copy")
            return
        }
        val clip = ClipData.newPlainText("", text)
        try {
            clip.description.extras = PersistableBundle().apply {
                putBoolean("android.content.extra.IS_SENSITIVE", true)
            }
        } catch (e: Exception) {
        }
        clipboard.setPrimaryClip(clip)
        toast("Copied")
    }

    // ---------- entry types (stored inside the encrypted title) ----------

    private fun splitTitle(raw: String): Pair<Char, String> =
        if (raw.length >= 2 && raw[1] == '\u001F') Pair(raw[0], raw.substring(2)) else Pair('N', raw)

    private fun joinTitle(type: Char, t: String): String = type.toString() + "\u001F" + t

    private fun typeName(c: Char): String = when (c) {
        'L' -> "Login"
        'J' -> "Journal"
        else -> "Note"
    }

    private fun todayTitle(): String = SimpleDateFormat("EEE, d MMM yyyy", Locale.getDefault()).format(Date())

    // ---------- vaults ----------

    private fun vp(id: String): SharedPreferences = getSharedPreferences("vault_" + id, Context.MODE_PRIVATE)

    private fun vaultIds(): List<String> =
        gp.getString("vaults", "")!!.split(",").filter { it.isNotEmpty() }

    private fun registerVault(id: String) {
        val ids = vaultIds()
        if (!ids.contains(id)) gp.edit().putString("vaults", (ids + id).joinToString(",")).apply()
    }

    private fun activateVault(id: String) {
        vault = id
        prefs = vp(id)
    }

    /** True if [pw] is the password 1 of any vault other than [except]. Runs PBKDF2, so call off the UI thread. */
    private fun collides(pw: String, except: String?): Boolean {
        var hit = false
        for (id in vaultIds()) {
            if (id == except) continue
            val p = vp(id)
            val k = Crypto.deriveKey(pw.toCharArray(), Crypto.unb64(p.getString("salt1", "")!!))
            if (Crypto.decrypt(k, p.getString("check1", "")!!) == "OK") hit = true
        }
        return hit
    }

    private fun folderTaken(uri: Uri, except: String): Boolean =
        vaultIds().any { it != except && vp(it).getString("folder", null) == uri.toString() }

    // ---------- storage (user-chosen folder via Android's folder picker) ----------

    private fun folderUri(p: SharedPreferences = prefs): Uri? = p.getString("folder", null)?.let { Uri.parse(it) }

    private fun hasFolderAccess(p: SharedPreferences = prefs): Boolean {
        val u = folderUri(p) ?: return false
        return try {
            val granted = contentResolver.persistedUriPermissions.any {
                it.uri == u && it.isReadPermission && it.isWritePermission
            }
            granted && DocumentFile.fromTreeUri(this, u)?.canWrite() == true
        } catch (e: Exception) {
            false
        }
    }

    private fun persistFolderPermission(uri: Uri) {
        try {
            contentResolver.takePersistableUriPermission(
                uri,
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            )
        } catch (e: Exception) {
        }
    }

    private fun releaseFolderPermission(uri: Uri) {
        try {
            contentResolver.releasePersistableUriPermission(
                uri,
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            )
        } catch (e: Exception) {
        }
    }

    private fun folderDisplay(): String {
        val u = folderUri() ?: return "(none)"
        return try {
            DocumentsContract.getTreeDocumentId(u).replace("primary:", "Internal storage/")
        } catch (e: Exception) {
            u.toString()
        }
    }

    private fun pickFolder(cb: (Uri?) -> Unit) {
        folderCallback = cb
        suppressLock = true
        folderLauncher.launch(null)
    }

    private fun listNoteFiles(folder: Uri? = folderUri()): List<DocumentFile> {
        if (folder == null) return emptyList()
        return try {
            val dir = DocumentFile.fromTreeUri(this, folder) ?: return emptyList()
            dir.listFiles().filter {
                it.isFile && (it.name ?: "").endsWith(".txt", ignoreCase = true)
            }
        } catch (e: Exception) {
            emptyList()
        }
    }

    private fun readNote(uri: Uri): NoteFile? {
        return try {
            val bytes = contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: return null
            if (bytes.size > 5_000_000) null
            else NoteFormat.parse(String(bytes, Charsets.US_ASCII))
        } catch (e: Exception) {
            null
        }
    }

    private fun writeText(uri: Uri, text: String) {
        val out = contentResolver.openOutputStream(uri, "wt") ?: throw IOException("cannot open")
        out.use { it.write(text.toByteArray(Charsets.US_ASCII)) }
    }

    private fun createNoteFile(): Uri {
        val u = folderUri() ?: throw IOException("no folder")
        val dir = DocumentFile.fromTreeUri(this, u) ?: throw IOException("no folder")
        val f = dir.createFile("text/plain", UUID.randomUUID().toString() + ".txt")
            ?: throw IOException("cannot create file")
        return f.uri
    }

    private fun deleteDoc(uri: Uri): Boolean {
        return try {
            DocumentsContract.deleteDocument(contentResolver, uri)
        } catch (e: Exception) {
            false
        }
    }

    private fun ownSalts(): Pair<String, String> =
        Pair(prefs.getString("salt1", "")!!, prefs.getString("salt2", "")!!)

    // ---------- lock / setup / restore ----------

    private fun showLock() {
        screen = "lock"
        if (vaultIds().isEmpty()) {
            startNewVault("v1", false)
        } else {
            showUnlock()
        }
    }

    private fun startNewVault(vid: String, adding: Boolean) {
        screen = if (adding) "addvault" else "lock"
        val p = vp(vid)
        if (!hasFolderAccess(p)) {
            showFolderSetup(vid, if (adding) "Choose a folder for the new vault" else "Choose a folder for your notes") {
                startNewVault(vid, adding)
            }
            return
        }
        val existing = findAnyNote(folderUri(p))
        if (existing != null) showRestore(vid, existing, adding) else showCreate(vid, adding)
    }

    private fun findAnyNote(folder: Uri?): NoteFile? {
        for (f in listNoteFiles(folder)) {
            val nf = readNote(f.uri)
            if (nf != null) return nf
        }
        return null
    }

    private fun showFolderSetup(vid: String, heading: String, onDone: () -> Unit) {
        val col = column()
        col.addView(label(heading, 22f))
        col.addView(
            label(
                "Pick (or create) a folder, for example Documents/Notes. " +
                    "Your encrypted entries are saved there as .txt files. " +
                    "You can change the folder later in Settings.\n\n" +
                    "Android doesn't allow choosing the top level of internal storage " +
                    "or the Downloads folder itself, so choose a sub-folder.", 14f
            )
        )
        col.addView(button("Choose folder") {
            pickFolder { uri ->
                if (uri == null) {
                    toast("No folder chosen")
                } else if (folderTaken(uri, vid)) {
                    toast("Another vault already uses that folder. Choose a different one.")
                } else {
                    persistFolderPermission(uri)
                    vp(vid).edit().putString("folder", uri.toString()).apply()
                    onDone()
                }
            }
        })
        scrollable(col)
    }

    private fun showCreate(vid: String, adding: Boolean) {
        val col = column()
        col.addView(label(if (adding) "Passwords for the new vault" else "Create your passwords", 22f))
        col.addView(
            label(
                "Password 1 unlocks the app and the entry titles.\n" +
                    "Password 2 encrypts the entry contents.\n" +
                    "If you forget them, your data can NOT be recovered.", 14f
            )
        )
        val a1 = pwField("Password 1")
        val a1b = pwField("Repeat password 1")
        val a2 = pwField("Password 2")
        val a2b = pwField("Repeat password 2")
        listOf(a1, a1b, a2, a2b).forEach { col.addView(it) }
        lateinit var btn: Button
        btn = button("Create") {
            val p1 = a1.text.toString()
            val p2 = a2.text.toString()
            when {
                p1.length < 6 || p2.length < 6 -> toast("Use at least 6 characters")
                p1 != a1b.text.toString() || p2 != a2b.text.toString() -> toast("Passwords don't match")
                p1 == p2 -> toast("Use two different passwords")
                else -> {
                    btn.isEnabled = false
                    toast("Working...")
                    async<SetupResult?>({
                        if (adding && collides(p1, null)) {
                            null
                        } else {
                            val s1 = Crypto.randomBytes(16)
                            val s2 = Crypto.randomBytes(16)
                            val k1 = Crypto.deriveKey(p1.toCharArray(), s1)
                            val k2 = Crypto.deriveKey(p2.toCharArray(), s2)
                            SetupResult(
                                Crypto.b64(s1), Crypto.b64(s2),
                                Crypto.encrypt(k1, "OK"), Crypto.encrypt(k2, "OK"),
                                k1, k2
                            )
                        }
                    }) { r ->
                        if (r == null) {
                            toast("That password 1 is already used by another vault. Choose a different one.")
                            btn.isEnabled = true
                        } else {
                            applySetup(vid, r, adding)
                        }
                    }
                }
            }
        }
        col.addView(btn)
        scrollable(col)
    }

    private fun showRestore(vid: String, nf: NoteFile, adding: Boolean) {
        val col = column()
        col.addView(label("Entries found in this folder", 22f))
        col.addView(label("Enter your existing passwords to unlock them.", 14f))
        val f1 = pwField("Password 1")
        val f2 = pwField("Password 2")
        col.addView(f1)
        col.addView(f2)
        lateinit var btn: Button
        btn = button("Unlock") {
            val p1 = f1.text.toString()
            val p2 = f2.text.toString()
            btn.isEnabled = false
            toast("Working...")
            async<SetupResult?>({
                val k1 = Crypto.deriveKey(p1.toCharArray(), Crypto.unb64(nf.salt1))
                val k2 = Crypto.deriveKey(p2.toCharArray(), Crypto.unb64(nf.salt2))
                if (Crypto.decrypt(k1, nf.encTitle) != null && Crypto.decrypt(k2, nf.encBody) != null &&
                    !(adding && collides(p1, null))
                ) {
                    SetupResult(
                        nf.salt1, nf.salt2,
                        Crypto.encrypt(k1, "OK"), Crypto.encrypt(k2, "OK"),
                        k1, k2
                    )
                } else null
            }) { r ->
                if (r == null) {
                    toast("Wrong passwords")
                    btn.isEnabled = true
                } else {
                    applySetup(vid, r, adding)
                }
            }
        }
        col.addView(btn)
        col.addView(button("Ignore these entries and create new passwords") { showCreate(vid, adding) })
        scrollable(col)
    }

    private fun applySetup(vid: String, r: SetupResult, adding: Boolean) {
        vp(vid).edit()
            .putString("salt1", r.salt1).putString("salt2", r.salt2)
            .putString("check1", r.check1).putString("check2", r.check2)
            .apply()
        registerVault(vid)
        if (adding) {
            toast("Vault added. Lock the app and unlock with its own passwords.")
            showSettings()
        } else {
            activateVault(vid)
            key1 = r.k1
            key2 = r.k2
            afterUnlock()
        }
    }

    private fun showUnlock() {
        val col = column()
        col.addView(label("Pocket Notes", 24f))
        val f = pwField("Password")
        col.addView(f)
        lateinit var btn: Button
        btn = button("Unlock") {
            val pw = f.text.toString()
            btn.isEnabled = false
            // Every vault is always tried, so timing doesn't reveal how many there are.
            async<Pair<String, SecretKey>?>({
                var found: Pair<String, SecretKey>? = null
                for (id in vaultIds()) {
                    val p = vp(id)
                    val k = Crypto.deriveKey(pw.toCharArray(), Crypto.unb64(p.getString("salt1", "")!!))
                    if (found == null && Crypto.decrypt(k, p.getString("check1", "")!!) == "OK") {
                        found = Pair(id, k)
                    }
                }
                found
            }) { r ->
                if (r == null) {
                    toast("Wrong password")
                    btn.isEnabled = true
                } else {
                    activateVault(r.first)
                    key1 = r.second
                    afterUnlock()
                }
            }
        }
        col.addView(btn)
        if (gp.contains("bio_data") && bioAvailable()) {
            col.addView(button("Use fingerprint") { unlockWithBio() })
        }
        scrollable(col)
    }

    private fun afterUnlock() {
        if (!hasFolderAccess()) {
            showFolderSetup(vault, "Choose your notes folder again") { afterUnlock() }
            return
        }
        showList()
        val p = pendingUri
        if (p != null) {
            pendingUri = null
            handleOpenUri(p)
        }
    }

    /** Asks for password 2 once per unlock session, then runs [next]. */
    private fun ensureKey2(next: () -> Unit) {
        if (key2 != null) {
            next()
            return
        }
        val input = pwField("Password 2")
        AlertDialog.Builder(this)
            .setTitle("Enter password 2")
            .setView(input)
            .setPositiveButton("OK") { _, _ ->
                val p = input.text.toString()
                toast("Working...")
                async<SecretKey?>({
                    val salt = Crypto.unb64(prefs.getString("salt2", "")!!)
                    val k = Crypto.deriveKey(p.toCharArray(), salt)
                    if (Crypto.decrypt(k, prefs.getString("check2", "")!!) == "OK") k else null
                }) { k ->
                    if (k == null) {
                        toast("Wrong password 2")
                    } else {
                        key2 = k
                        next()
                    }
                }
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    // ---------- fingerprint ----------

    private fun bioAvailable(): Boolean =
        BiometricManager.from(this)
            .canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG) ==
            BiometricManager.BIOMETRIC_SUCCESS

    private fun bioKey(create: Boolean): SecretKey? {
        val ks = KeyStore.getInstance("AndroidKeyStore")
        ks.load(null)
        val existing = ks.getKey(BIO_ALIAS, null) as? SecretKey
        if (existing != null || !create) return existing
        val kg = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        kg.init(
            KeyGenParameterSpec.Builder(
                BIO_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .setUserAuthenticationRequired(true)
                .setInvalidatedByBiometricEnrollment(true)
                .build()
        )
        return kg.generateKey()
    }

    private fun disableBio() {
        gp.edit().remove("bio_iv").remove("bio_data").remove("bio_vault").apply()
        try {
            val ks = KeyStore.getInstance("AndroidKeyStore")
            ks.load(null)
            ks.deleteEntry(BIO_ALIAS)
        } catch (e: Exception) {
        }
    }

    private fun promptBio(cipher: Cipher, title: String, onOk: (Cipher) -> Unit) {
        val prompt = BiometricPrompt(
            this, ContextCompat.getMainExecutor(this),
            object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    val c = result.cryptoObject?.cipher ?: return
                    try {
                        onOk(c)
                    } catch (e: Exception) {
                        toast("Fingerprint failed")
                    }
                }

                override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                    if (errorCode != BiometricPrompt.ERROR_USER_CANCELED &&
                        errorCode != BiometricPrompt.ERROR_NEGATIVE_BUTTON
                    ) toast(errString.toString())
                }
            })
        val info = BiometricPrompt.PromptInfo.Builder()
            .setTitle(title)
            .setNegativeButtonText("Cancel")
            .setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG)
            .build()
        prompt.authenticate(info, BiometricPrompt.CryptoObject(cipher))
    }

    private fun enableBio() {
        val k1 = key1 ?: return
        val vid = vault
        try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, bioKey(true))
            promptBio(cipher, "Confirm fingerprint") { c ->
                val enc = c.doFinal(k1.encoded)
                gp.edit()
                    .putString("bio_iv", Crypto.b64(c.iv))
                    .putString("bio_data", Crypto.b64(enc))
                    .putString("bio_vault", vid)
                    .apply()
                toast("Fingerprint unlock enabled")
                showSettings()
            }
        } catch (e: Exception) {
            toast("Fingerprint unlock is not available")
        }
    }

    private fun unlockWithBio() {
        try {
            val vid = gp.getString("bio_vault", "") ?: ""
            val key = bioKey(false)
            if (key == null || !vaultIds().contains(vid)) {
                disableBio()
                toast("Fingerprint unlock was reset. Use your password.")
                showUnlock()
                return
            }
            val iv = Crypto.unb64(gp.getString("bio_iv", "")!!)
            val data = Crypto.unb64(gp.getString("bio_data", "")!!)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
            promptBio(cipher, "Unlock") { c ->
                val k = SecretKeySpec(c.doFinal(data), "AES")
                if (Crypto.decrypt(k, vp(vid).getString("check1", "")!!) == "OK") {
                    activateVault(vid)
                    key1 = k
                    afterUnlock()
                } else {
                    disableBio()
                    toast("Fingerprint unlock reset. Use your password.")
                    showUnlock()
                }
            }
        } catch (e: KeyPermanentlyInvalidatedException) {
            disableBio()
            toast("Fingerprints changed. Use your password, then re-enable in Settings.")
            showUnlock()
        } catch (e: Exception) {
            toast("Fingerprint unlock unavailable")
        }
    }

    // ---------- entry list ----------

    private fun loadEntries(): List<Entry> {
        val k1 = key1 ?: return emptyList()
        val (s1, s2) = ownSalts()
        val res = ArrayList<Entry>()
        for (f in listNoteFiles()) {
            val nf = readNote(f.uri) ?: continue
            val own = nf.salt1 == s1 && nf.salt2 == s2
            val title: String
            if (own) {
                val raw = Crypto.decrypt(k1, nf.encTitle)
                if (raw == null) {
                    title = "(unreadable)"
                } else {
                    val (ty, tt) = splitTitle(raw)
                    title = "[" + typeName(ty) + "] " + (if (tt.isBlank()) "(untitled)" else tt)
                }
            } else {
                title = "(different passwords)"
            }
            res.add(Entry(f.uri, nf, title, f.lastModified(), !own))
        }
        return res
    }

    private fun showList() {
        screen = "list"
        if (key1 == null) {
            showLock()
            return
        }
        val col = column()
        col.addView(label("My entries", 22f))

        val row1 = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        row1.addView(button("New") {
            AlertDialog.Builder(this)
                .setTitle("New entry")
                .setItems(arrayOf("Login (website / app)", "Journal entry", "Note")) { _, which ->
                    val type = charArrayOf('L', 'J', 'N')[which]
                    ensureKey2 { showEditor(null, type, if (type == 'J') todayTitle() else "", "") }
                }
                .show()
        }, weight())
        row1.addView(button("Open file") {
            suppressLock = true
            openDocLauncher.launch(arrayOf("*/*"))
        }, weight())
        col.addView(row1)

        val search = EditText(this).apply {
            hint = "Search titles"
            setSingleLine(true)
            setText(query)
        }
        col.addView(search)

        val status = label("Loading...", 12f)
        col.addView(status)

        val adapter = ArrayAdapter<String>(this, android.R.layout.simple_list_item_1, ArrayList<String>())
        val lv = ListView(this)
        lv.adapter = adapter
        col.addView(lv, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        var shown: List<Entry> = emptyList()

        fun refresh() {
            val q = query.trim().lowercase()
            var l: List<Entry> = if (q.isEmpty()) allEntries else allEntries.filter { it.title.lowercase().contains(q) }
            l = if (gp.getString("sort", "new") == "title") l.sortedBy { it.title.lowercase() }
            else l.sortedByDescending { it.modified }
            shown = l
            adapter.clear()
            adapter.addAll(l.map { it.title })
            adapter.notifyDataSetChanged()
            status.text = l.size.toString() + " entr" + (if (l.size == 1) "y" else "ies") + ". Long-press to delete."
        }

        search.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, a: Int) {}
            override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: Editable?) {
                query = s?.toString() ?: ""
                refresh()
            }
        })

        lv.setOnItemClickListener { _, _, pos, _ ->
            val e = shown[pos]
            if (e.foreign) askForeign(e.nf) else ensureKey2 { openOwn(e.uri, e.nf) }
        }
        lv.setOnItemLongClickListener { _, _, pos, _ ->
            val e = shown[pos]
            AlertDialog.Builder(this)
                .setTitle("Delete entry?")
                .setMessage(e.title)
                .setPositiveButton("Delete") { _, _ ->
                    if (!deleteDoc(e.uri)) toast("Could not delete the file")
                    showList()
                }
                .setNegativeButton("Cancel", null)
                .show()
            true
        }

        val row2 = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        val sortText = if (gp.getString("sort", "new") == "title") "Sort: A-Z" else "Sort: Newest"
        row2.addView(button(sortText) {
            val next = if (gp.getString("sort", "new") == "title") "new" else "title"
            gp.edit().putString("sort", next).apply()
            showList()
        }, weight())
        row2.addView(button("Settings") { showSettings() }, weight())
        row2.addView(button("Lock") { lockNow() }, weight())
        col.addView(row2)

        setContentView(col)

        async({ loadEntries() }) { list ->
            if (key1 != null && screen == "list") {
                allEntries = list
                refresh()
            }
        }
    }

    private fun openOwn(uri: Uri, nf: NoteFile) {
        val k1 = key1 ?: return
        val k2 = key2 ?: return
        val raw = Crypto.decrypt(k1, nf.encTitle)
        val b = Crypto.decrypt(k2, nf.encBody)
        if (raw == null || b == null) {
            toast("Could not decrypt this entry")
            return
        }
        val (type, title) = splitTitle(raw)
        showEditor(uri, type, title, b)
    }

    // ---------- opening files from anywhere ----------

    private fun handleOpenUri(uri: Uri) {
        if (key1 == null) {
            pendingUri = uri
            return
        }
        val nf = readNote(uri)
        if (nf == null) {
            toast("This is not a notes file made by this app")
            return
        }
        val (s1, s2) = ownSalts()
        if (nf.salt1 == s1 && nf.salt2 == s2) {
            ensureKey2 { openOwn(uri, nf) }
        } else {
            askForeign(nf)
        }
    }

    /** An entry encrypted with a different set of passwords: ask for them, show read-only. */
    private fun askForeign(nf: NoteFile) {
        val box = column()
        box.addView(label("This entry uses a different set of passwords.", 14f))
        val a = pwField("Password 1 of this entry")
        val b = pwField("Password 2 of this entry")
        box.addView(a)
        box.addView(b)
        AlertDialog.Builder(this)
            .setTitle("Open entry")
            .setView(box)
            .setPositiveButton("Open") { _, _ ->
                val p1 = a.text.toString()
                val p2 = b.text.toString()
                toast("Working...")
                async<Pair<String, String>?>({
                    val k1 = Crypto.deriveKey(p1.toCharArray(), Crypto.unb64(nf.salt1))
                    val k2 = Crypto.deriveKey(p2.toCharArray(), Crypto.unb64(nf.salt2))
                    val t = Crypto.decrypt(k1, nf.encTitle)
                    val body = Crypto.decrypt(k2, nf.encBody)
                    if (t != null && body != null) Pair(t, body) else null
                }) { r ->
                    if (r == null) toast("Wrong passwords") else showViewer(r.first, r.second)
                }
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun showViewer(rawTitle: String, rawBody: String) {
        screen = "viewer"
        val (ty, tt) = splitTitle(rawTitle)
        val readable: String = if (ty == 'L') {
            try {
                val j = JSONObject(rawBody)
                "Username: " + j.optString("u") + "\nPassword: " + j.optString("p") + "\n\n" + j.optString("n")
            } catch (e: Exception) {
                rawBody
            }
        } else {
            rawBody
        }
        val col = column()
        col.addView(label("[" + typeName(ty) + "] " + (if (tt.isBlank()) "(untitled)" else tt), 20f))
        val tv = TextView(this).apply {
            text = readable
            textSize = 16f
            setTextIsSelectable(true)
        }
        col.addView(
            ScrollView(this).apply { addView(tv) },
            LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f)
        )
        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        row.addView(button("Import into this vault") {
            ensureKey2 {
                val k1 = key1
                val k2 = key2
                if (k1 != null && k2 != null) {
                    try {
                        val uri = createNoteFile()
                        val (s1, s2) = ownSalts()
                        writeText(uri, NoteFormat.build(s1, s2, Crypto.encrypt(k1, rawTitle), Crypto.encrypt(k2, rawBody)))
                        toast("Imported")
                        showList()
                    } catch (e: Exception) {
                        toast("Could not import: folder not accessible")
                    }
                }
            }
        }, weight())
        row.addView(button("Close") { showList() }, weight())
        col.addView(row)
        setContentView(col)
    }

    // ---------- editor ----------

    private fun showEditor(uri: Uri?, type: Char, title: String, body: String) {
        screen = "editor"
        target = uri
        editType = type
        initialTitle = title
        userEdit = null
        passEdit = null

        val col = column()
        col.addView(label(typeName(type), 14f))

        val t = EditText(this).apply {
            hint = if (type == 'L') "Site or app name" else "Title"
            setText(title)
            setSingleLine(true)
        }
        titleEdit = t
        col.addView(t)

        var notes = body
        if (type == 'L') {
            var u = ""
            var p = ""
            try {
                val j = JSONObject(body)
                u = j.optString("u")
                p = j.optString("p")
                notes = j.optString("n")
            } catch (e: Exception) {
                notes = body
            }
            val ue = EditText(this).apply {
                hint = "Username or email"
                setText(u)
                inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS
            }
            val pe = pwField("Password")
            pe.setText(p)
            userEdit = ue
            passEdit = pe
            col.addView(ue)
            col.addView(pe)
            val tools = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
            tools.addView(button("Generate") {
                pe.setText(generatePassword())
                setPwVisible(pe, true)
            }, weight())
            tools.addView(button("Copy password") { copySensitive(pe.text.toString()) }, weight())
            tools.addView(button("Copy user") { copySensitive(ue.text.toString()) }, weight())
            col.addView(tools)
        }

        val b = EditText(this).apply {
            hint = if (type == 'L') "Notes" else "Write here..."
            setText(notes)
            gravity = Gravity.TOP or Gravity.START
            inputType = InputType.TYPE_CLASS_TEXT or
                InputType.TYPE_TEXT_FLAG_MULTI_LINE or
                InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
        }
        bodyEdit = b
        col.addView(b, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        val row = LinearLayout(this).apply { orientation = LinearLayout.HORIZONTAL }
        row.addView(button("Save") { if (saveCurrent()) toast("Saved") }, weight())
        row.addView(button("Save & close") {
            saveCurrent()
            showList()
        }, weight())
        col.addView(row)
        setContentView(col)
    }

    private fun saveCurrent(): Boolean {
        val k1 = key1 ?: return false
        val k2 = key2 ?: return false
        val type = editType
        val t = titleEdit?.text?.toString()?.trim().orEmpty()
        val notes = bodyEdit?.text?.toString().orEmpty()

        val body: String
        val empty: Boolean
        if (type == 'L') {
            val u = userEdit?.text?.toString().orEmpty()
            val p = passEdit?.text?.toString().orEmpty()
            body = JSONObject().put("u", u).put("p", p).put("n", notes).toString()
            empty = u.isEmpty() && p.isEmpty() && notes.isBlank()
        } else {
            body = notes
            empty = notes.isBlank()
        }
        if (empty && (t.isEmpty() || (target == null && t == initialTitle))) return true // nothing to save

        val shownTitle = when {
            t.isNotEmpty() -> t
            type == 'L' -> "(untitled)"
            else -> notes.trim().lineSequence().first().take(40)
        }
        val (s1, s2) = ownSalts()
        val content = NoteFormat.build(
            s1, s2,
            Crypto.encrypt(k1, joinTitle(type, shownTitle)),
            Crypto.encrypt(k2, body)
        )
        return try {
            val uri = target ?: createNoteFile().also { target = it }
            try {
                writeText(uri, content)
            } catch (e: Exception) {
                // The file may be read-only (opened from another app): save a copy in the notes folder
                val copy = createNoteFile()
                writeText(copy, content)
                target = copy
                toast("Original is read-only. Saved a copy in your notes folder.")
            }
            true
        } catch (e: Exception) {
            toast("Could not save: notes folder not accessible")
            false
        }
    }

    // ---------- settings ----------

    private fun valueLabel(labels: Array<String>, values: IntArray, v: Int): String {
        val i = values.indexOf(v)
        return if (i >= 0) labels[i] else labels[0]
    }

    private fun pickSetting(title: String, labels: Array<String>, values: IntArray, key: String, def: Int) {
        val cur = values.indexOf(gp.getInt(key, def))
        AlertDialog.Builder(this)
            .setTitle(title)
            .setSingleChoiceItems(labels, cur) { d, which ->
                gp.edit().putInt(key, values[which]).apply()
                d.dismiss()
                showSettings()
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun showSettings() {
        screen = "settings"
        val col = column()
        col.addView(label("Settings", 22f))

        col.addView(label("Notes folder:\n" + folderDisplay(), 14f))
        col.addView(button("Change notes folder") { changeFolder() })

        col.addView(button("Auto-lock: " + valueLabel(lockLabels, lockValues, gp.getInt("autolock_s", 0))) {
            pickSetting("Auto-lock", lockLabels, lockValues, "autolock_s", 0)
        })
        col.addView(button("Clear clipboard: " + valueLabel(clipLabels, clipValues, gp.getInt("clip_s", 30))) {
            pickSetting("Clear copied text", clipLabels, clipValues, "clip_s", 30)
        })

        if (bioAvailable()) {
            if (gp.contains("bio_data") && gp.getString("bio_vault", "") == vault) {
                col.addView(button("Disable fingerprint unlock") {
                    disableBio()
                    showSettings()
                })
            } else {
                col.addView(button("Enable fingerprint unlock") { enableBio() })
            }
            col.addView(
                label(
                    "Anyone whose fingerprint is saved on this phone will be able to open this vault with it.", 12f
                )
            )
        }

        col.addView(button("Change passwords") { changePasswords() })
        if (vaultIds().size < 2) {
            col.addView(button("Add another vault (separate passwords)") {
                startNewVault("v2", true)
            })
        }
        col.addView(button("About") { showAbout() })
        col.addView(button("Back") { showList() })
        scrollable(col)
    }

    private fun showAbout() {
        screen = "about"
        val col = column()
        col.addView(label("About", 22f))
        col.addView(
            label(
                "Pocket Notes keeps logins, journal entries and notes encrypted on your phone. " +
                    "Nothing is sent anywhere: the app has no internet access, no account and no cloud.\n\n" +
                    "PASSWORDS\n" +
                    "Password 1 unlocks the app and the entry titles. Password 2 unlocks the entry contents " +
                    "and is asked once per session. Neither password is stored anywhere. " +
                    "Which entries you see depends on the passwords you enter.\n\n" +
                    "ENCRYPTION\n" +
                    "AES-256-GCM, which also detects tampering. Keys are derived from your passwords with " +
                    "PBKDF2-HMAC-SHA256 (200,000 iterations) and random salts. Every entry uses a fresh random IV.\n\n" +
                    "STORAGE\n" +
                    "Each entry is a .txt file in the folder you choose: a header with the salts, the encrypted " +
                    "title and the encrypted content. Copy the folder to back it up. The files open on any phone " +
                    "that has this app and the same passwords.\n\n" +
                    "PROTECTION\n" +
                    "Keys exist only in memory while unlocked. The app locks automatically, blocks screenshots and " +
                    "can clear the clipboard. Fingerprint unlock keeps your password-1 key in the Android Keystore.\n\n" +
                    "LIMITS\n" +
                    "Forgotten passwords cannot be recovered. Anyone who knows your passwords can read your entries, " +
                    "so keep them private. Version 3.1.", 14f
            )
        )
        col.addView(button("Run self-test") {
            toast("Testing...")
            async({ Crypto.selfTest() }) { ok ->
                toast(if (ok) "Self-test passed" else "Self-test FAILED")
            }
        })
        col.addView(button("Back") { showSettings() })
        scrollable(col)
    }

    private fun changeFolder() {
        pickFolder { uri ->
            if (uri == null) {
                toast("No folder chosen")
            } else {
                val old = folderUri()
                if (old != null && old == uri) {
                    toast("That is already your notes folder")
                } else if (folderTaken(uri, vault)) {
                    toast("Another vault already uses that folder")
                } else {
                    persistFolderPermission(uri)
                    val hasNotes = listNoteFiles().any { readNote(it.uri) != null }
                    if (!hasNotes) {
                        switchFolder(uri, false)
                    } else {
                        AlertDialog.Builder(this)
                            .setTitle("Move existing entries?")
                            .setMessage("Move your entries to the new folder, or just start using the new folder?")
                            .setPositiveButton("Move") { _, _ -> switchFolder(uri, true) }
                            .setNeutralButton("Just switch") { _, _ -> switchFolder(uri, false) }
                            .setNegativeButton("Cancel") { _, _ -> releaseFolderPermission(uri) }
                            .show()
                    }
                }
            }
        }
    }

    private fun switchFolder(newUri: Uri, move: Boolean) {
        val oldUri = folderUri()
        toast("Working...")
        async({
            var moved = 0
            var failed = 0
            if (move) {
                val dst = DocumentFile.fromTreeUri(this, newUri)
                for (f in listNoteFiles(oldUri)) {
                    try {
                        val bytes = contentResolver.openInputStream(f.uri)?.use { it.readBytes() }
                            ?: throw IOException("read")
                        if (NoteFormat.parse(String(bytes, Charsets.US_ASCII)) == null) continue
                        val nf = dst?.createFile("text/plain", f.name ?: (UUID.randomUUID().toString() + ".txt"))
                            ?: throw IOException("create")
                        val out = contentResolver.openOutputStream(nf.uri, "wt") ?: throw IOException("write")
                        out.use { it.write(bytes) }
                        DocumentsContract.deleteDocument(contentResolver, f.uri)
                        moved++
                    } catch (e: Exception) {
                        failed++
                    }
                }
            }
            Pair(moved, failed)
        }) { r ->
            prefs.edit().putString("folder", newUri.toString()).apply()
            if (oldUri != null && oldUri != newUri) releaseFolderPermission(oldUri)
            toast(
                if (move) "Moved " + r.first + " entr" + (if (r.first == 1) "y" else "ies") +
                    (if (r.second > 0) ", " + r.second + " failed" else "")
                else "Notes folder changed"
            )
            showSettings()
        }
    }

    private fun changePasswords() {
        val box = column()
        val c1 = pwField("Current password 1")
        val c2 = pwField("Current password 2")
        val n1 = pwField("New password 1")
        val n1b = pwField("Repeat new password 1")
        val n2 = pwField("New password 2")
        val n2b = pwField("Repeat new password 2")
        listOf(c1, c2, n1, n1b, n2, n2b).forEach { box.addView(it) }
        box.addView(
            label(
                "All entries in this notes folder are re-encrypted. Entries stored elsewhere keep their old passwords. " +
                    "Make a backup of the folder first.", 12f
            )
        )
        AlertDialog.Builder(this)
            .setTitle("Change passwords")
            .setView(ScrollView(this).apply { addView(box) })
            .setPositiveButton("Change") { _, _ ->
                val cp1 = c1.text.toString()
                val cp2 = c2.text.toString()
                val np1 = n1.text.toString()
                val np2 = n2.text.toString()
                when {
                    np1.length < 6 || np2.length < 6 -> toast("Use at least 6 characters")
                    np1 != n1b.text.toString() || np2 != n2b.text.toString() -> toast("New passwords don't match")
                    np1 == np2 -> toast("Use two different passwords")
                    else -> doChangePasswords(cp1, cp2, np1, np2)
                }
            }
            .setNegativeButton("Cancel", null)
            .show()
    }

    private fun doChangePasswords(cp1: String, cp2: String, np1: String, np2: String) {
        toast("Working... please wait")
        val vid = vault
        async({
            val os1 = prefs.getString("salt1", "")!!
            val os2 = prefs.getString("salt2", "")!!
            val ok1 = Crypto.deriveKey(cp1.toCharArray(), Crypto.unb64(os1))
            val ok2 = Crypto.deriveKey(cp2.toCharArray(), Crypto.unb64(os2))
            val valid = Crypto.decrypt(ok1, prefs.getString("check1", "")!!) == "OK" &&
                Crypto.decrypt(ok2, prefs.getString("check2", "")!!) == "OK"
            if (!valid) {
                ChangeResult(1)
            } else if (collides(np1, vid)) {
                ChangeResult(2)
            } else {
                val ns1 = Crypto.randomBytes(16)
                val ns2 = Crypto.randomBytes(16)
                val nk1 = Crypto.deriveKey(np1.toCharArray(), ns1)
                val nk2 = Crypto.deriveKey(np2.toCharArray(), ns2)
                val s1 = Crypto.b64(ns1)
                val s2 = Crypto.b64(ns2)
                var done = 0
                var failed = 0
                var skipped = 0
                for (f in listNoteFiles()) {
                    val nf = readNote(f.uri) ?: continue
                    if (nf.salt1 != os1 || nf.salt2 != os2) {
                        skipped++
                        continue
                    }
                    val t = Crypto.decrypt(ok1, nf.encTitle)
                    val b = Crypto.decrypt(ok2, nf.encBody)
                    if (t == null || b == null) {
                        failed++
                        continue
                    }
                    try {
                        writeText(f.uri, NoteFormat.build(s1, s2, Crypto.encrypt(nk1, t), Crypto.encrypt(nk2, b)))
                        done++
                    } catch (e: Exception) {
                        failed++
                    }
                }
                ChangeResult(
                    0, s1, s2,
                    Crypto.encrypt(nk1, "OK"), Crypto.encrypt(nk2, "OK"),
                    nk1, nk2, done, failed, skipped
                )
            }
        }) { r ->
            when (r.status) {
                1 -> toast("Current passwords are wrong")
                2 -> toast("That password 1 is already used by another vault. Choose a different one.")
                else -> {
                    prefs.edit()
                        .putString("salt1", r.salt1).putString("salt2", r.salt2)
                        .putString("check1", r.check1).putString("check2", r.check2)
                        .apply()
                    key1 = r.k1
                    key2 = r.k2
                    if (gp.getString("bio_vault", "") == vid) disableBio() // it held the old key
                    toast(
                        "Passwords changed. Re-encrypted " + r.done + " entr" + (if (r.done == 1) "y" else "ies") +
                            (if (r.failed > 0) ", " + r.failed + " failed" else "") +
                            (if (r.skipped > 0) ", " + r.skipped + " skipped" else "")
                    )
                    showSettings()
                }
            }
        }
    }
}
