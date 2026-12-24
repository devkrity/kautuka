package dev.devkrity.kautuka

import javax.crypto.KeyGenerator
import kotlin.io.path.createTempDirectory

// Standalone JVM regression test. Android supplies its non-exportable Keystore
// handle at runtime. No emulator, app installation or network session is needed.
fun main() {
    val directory = createTempDirectory("chat-cache-").toFile()
    val generator = KeyGenerator.getInstance("AES").apply { init(256) }
    val key = generator.generateKey()
    fun scope(certificate: String = "pin", pairing: String = "pair", owner: String = "alice") =
        ChatCache(directory, certificate, pairing, owner) { key }
    val payload = """{"events":[{"message":"private message 🐦"}]}"""
    val revision = "revision-must-not-leak"
    try {
        val cache = scope()
        cache.write("agent", "chat", revision, payload)
        val first = directory.listFiles()!!.single()
        val original = first.readBytes()
        check(!original.decodeToString().contains("private message"))
        check(!original.decodeToString().contains(revision))
        check(first.name.matches(Regex("[0-9a-f]{64}")))
        check(scope().read("agent", "chat")?.revision == revision)
        check(scope().read("agent", "chat")?.payload == payload)
        check(scope(owner = "other").read("agent", "chat") == null)
        check(scope(certificate = "other").read("agent", "chat") == null)
        check(scope(pairing = "other").read("agent", "chat") == null)
        check(cache.read("agent", "other") == null && cache.read("other", "chat") == null)
        cache.write("agent", "chat", revision, payload)
        check(!first.readBytes().contentEquals(original))
        cache.write("agent", "other", revision, payload)
        val other = directory.listFiles()!!.single { it != first }
        other.writeBytes(original)
        check(cache.read("agent", "other") == null) // Valid bytes under a different scope.
        first.writeBytes(original.clone().also { it[it.lastIndex] = (it.last().toInt() xor 1).toByte() })
        check(cache.read("agent", "chat") == null)
        check(!first.exists())
        first.writeBytes(original)
        val missing = ChatCache(directory, "pin", "pair", "alice") { create -> check(!create); null }
        check(missing.read("agent", "chat") == null)
        val rotated = ChatCache(directory, "pin", "pair", "alice") { generator.generateKey() }
        check(rotated.read("agent", "chat") == null)
        first.writeBytes(ByteArray(ChatCache.maxBytes + 512))
        check(cache.read("agent", "chat") == null)
        cache.write("agent", "chat", revision, "🌲".repeat(ChatCache.maxBytes / 3))
        check(cache.read("agent", "chat") == null)
        repeat(20) { cache.write("agent", "chat-$it", revision, payload) }
        check(directory.listFiles()!!.size == ChatCache.maxEntries)
        check(cache.read("agent", "chat-19")?.payload == payload)
        println("Chat cache scope, integrity, key loss, size and eviction checks passed")
    } finally {
        directory.deleteRecursively()
    }
}
