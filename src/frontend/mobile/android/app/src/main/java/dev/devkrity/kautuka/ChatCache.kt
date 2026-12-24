package dev.devkrity.kautuka

import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.security.MessageDigest
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

// Only the authenticated transport creates this scope. Callers serialize operations
// with pairing changes. No token, pairing secret or private key belongs in an entry.
internal class ChatCache(
    private val directory: File,
    private val certificate: String,
    private val pairing: String,
    val owner: String,
    private val key: (create: Boolean) -> SecretKey?
) {
    companion object {
        const val maxBytes = 512 * 1024
        const val maxEntries = 8
        private const val ivBytes = 12
        private const val overhead = ivBytes + 16
    }

    class Entry(val revision: String, val payload: String)

    private fun scope(agent: String, session: String): ByteArray {
        require(pairing.isNotBlank() && certificate.isNotBlank())
        require(listOf(owner, agent, session).all { it.isNotBlank() && it.length <= 512 })
        val bytes = ByteArrayOutputStream()
        DataOutputStream(bytes).use { output ->
            for (value in listOf("kautuka-public-snapshot-v1", certificate, pairing, owner, agent, session))
                output.writeUTF(value)
        }
        return bytes.toByteArray()
    }

    private fun file(scope: ByteArray): File {
        val digest = MessageDigest.getInstance("SHA-256").digest(scope)
        val name = digest.joinToString("") { (it.toInt() and 255).toString(16).padStart(2, '0') }
        return File(directory, name)
    }

    fun read(agent: String, session: String): Entry? {
        val context = scope(agent, session)
        val source = file(context)
        if (!source.isFile) return null
        return try {
            val size = source.length()
            require(size in (overhead + 1L)..(maxBytes + overhead).toLong())
            val sealed = ByteArray(size.toInt())
            DataInputStream(source.inputStream()).use {
                it.readFully(sealed)
                require(it.read() == -1)
            }
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key(false) ?: return null, GCMParameterSpec(128, sealed, 0, ivBytes))
            cipher.updateAAD(context)
            val plain = cipher.doFinal(sealed, ivBytes, sealed.size - ivBytes)
            try {
                DataInputStream(plain.inputStream()).use {
                    val revision = it.readUTF()
                    require(revision.isNotBlank() && revision.length <= 512 && it.available() > 0)
                    Entry(revision, plain.decodeToString(plain.size - it.available(), throwOnInvalidSequence = true))
                }
            } finally {
                plain.fill(0)
            }
        } catch (_: Exception) {
            source.delete()
            null
        }
    }

    fun write(agent: String, session: String, revision: String, payload: String) {
        val context = scope(agent, session)
        val target = file(context)
        if (revision.isBlank() || revision.length > 512 || payload.isBlank() || payload.length > maxBytes) return
        val encoded = ByteArrayOutputStream()
        DataOutputStream(encoded).use { it.writeUTF(revision) }
        val header = encoded.toByteArray()
        val body = payload.toByteArray(Charsets.UTF_8)
        if (header.size + body.size > maxBytes) return
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key(true) ?: return)
        cipher.updateAAD(context)
        val plain = header + body
        body.fill(0)
        val sealed = try {
            cipher.doFinal(plain)
        } finally {
            plain.fill(0)
        }
        val iv = cipher.iv
        check(iv.size == ivBytes && sealed.size <= maxBytes + 16)
        check(directory.isDirectory || directory.mkdirs())
        val temporary = File(directory, "writing")
        try {
            temporary.outputStream().use {
                it.write(iv)
                it.write(sealed)
            }
            // Android replaces the entry atomically. On filesystems that refuse
            // replacement, a failed retry is a cache miss. Both files are encrypted.
            if (!temporary.renameTo(target)) {
                check(target.isFile && target.delete() && temporary.renameTo(target))
            }
        } finally {
            temporary.delete()
        }
        directory.listFiles()?.filter { it != target }?.sortedByDescending { it.lastModified() }
            ?.drop(maxEntries - 1)?.forEach { it.delete() }
    }
}
