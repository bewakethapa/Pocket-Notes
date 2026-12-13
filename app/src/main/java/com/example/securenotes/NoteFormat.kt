package com.example.securenotes

/**
 * A note file is plain ASCII text with 3 lines:
 *   SN1 <salt1> <salt2>     (salts are not secret; they let the file be opened anywhere)
 *   <encrypted title>       (key from password 1)
 *   <encrypted body>        (key from password 2)
 */
class NoteFile(
    val salt1: String,
    val salt2: String,
    val encTitle: String,
    val encBody: String
)

object NoteFormat {
    fun parse(text: String): NoteFile? {
        val lines = text.split("\n")
        if (lines.size < 3) return null
        val header = lines[0].trim().split(" ")
        if (header.size != 3 || header[0] != "SN1") return null
        return NoteFile(header[1], header[2], lines[1].trim(), lines[2].trim())
    }

    fun build(salt1: String, salt2: String, encTitle: String, encBody: String): String =
        "SN1 " + salt1 + " " + salt2 + "\n" + encTitle + "\n" + encBody + "\n"
}
