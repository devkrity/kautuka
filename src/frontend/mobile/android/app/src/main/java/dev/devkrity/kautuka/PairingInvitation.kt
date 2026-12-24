package dev.devkrity.kautuka

import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Base64
import android.util.JsonReader
import android.util.JsonToken
import java.io.StringReader
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.util.UUID

// Never include the credential-bearing payload in a data class, exception message or event.
internal class PairingInvitation private constructor(
    val id: String, val secret: String, val peer: String, val certificate: String, val key: String
) {
    val ownerSignIn get() = key.isEmpty()

    companion object {
        private const val prefix = "kautuka://pair#"
        private const val urlFlags = Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP
        private val fields = setOf("id", "secret", "peer", "certificate", "key", "enrollment", "expiresAt")

        fun parse(link: String): PairingInvitation {
            require(link.length < 12000 && link.startsWith(prefix))
            val encoded = link.substring(prefix.length)
            val bytes = Base64.decode(encoded, urlFlags)
            require(Base64.encodeToString(bytes, urlFlags) == encoded)
            val values = mutableMapOf<String, String>()
            JsonReader(StringReader(bytes.decodeToString(throwOnInvalidSequence = true))).use { reader ->
                reader.beginObject()
                while (reader.hasNext()) {
                    val name = reader.nextName()
                    require(name in fields && name !in values && reader.peek() == JsonToken.STRING)
                    values[name] = reader.nextString()
                }
                reader.endObject()
                require(reader.peek() == JsonToken.END_DOCUMENT)
            }

            val id = values.getValue("id")
            val secret = values.getValue("secret")
            require(id.matches(Regex("[a-f0-9]{32}")) && secret.matches(Regex("[a-f0-9]{64}")))
            val peer = values.getValue("peer")
            val parts = peer.split('.')
            require(parts.size == 4 && parts[0] == "100" && parts[1].toInt() in 64..127 &&
                parts.all { it.toInt() in 0..255 && it.toInt().toString() == it })
            val key = if ("enrollment" in values) {
                require("key" !in values && values["enrollment"] == "owner-browser")
                ""
            } else values.getValue("key").also { require(it.matches(Regex("tskey-auth-[A-Za-z0-9_-]{1,512}"))) }

            val certificate = values.getValue("certificate")
            val der = Base64.decode(certificate, Base64.NO_WRAP)
            require(Base64.encodeToString(der, Base64.NO_WRAP) == certificate)
            val cert = CertificateFactory.getInstance("X.509")
                .generateCertificate(der.inputStream()) as X509Certificate
            require(cert.encoded.contentEquals(der))
            require(cert.subjectAlternativeNames?.any { it[0] == 2 && it[1] == "kautuka.internal" } == true)
            cert.checkValidity()
            return PairingInvitation(id, secret, peer, certificate, key)
        }
    }
}

// Only a random reference and a non-secret summary cross the bridge for ACTION_VIEW.
// Never replace an invitation already being reviewed, even if a second app sends a new intent.
internal object InvitationReview {
    private const val lifetimeMs = 300000L
    private class Entry(val invitation: PairingInvitation) {
        val handle = "review:" + UUID.randomUUID()
        val expires = SystemClock.elapsedRealtime() + lifetimeMs
    }
    private var entry: Entry? = null

    private fun current(): Entry? {
        if ((entry?.expires ?: 0) <= SystemClock.elapsedRealtime()) entry = null
        return entry
    }

    @Synchronized fun offer(invitation: PairingInvitation): Boolean {
        if (current() != null) return false
        val offered = Entry(invitation)
        entry = offered
        val handle = offered.handle
        Handler(Looper.getMainLooper()).postDelayed({ dismiss(handle) }, lifetimeMs)
        return true
    }

    @Synchronized fun summary() = current()?.let {
        com.facebook.react.bridge.Arguments.createMap().apply {
            putString("handle", it.handle)
            putString("peer", it.invitation.peer)
            putBoolean("ownerSignIn", it.invitation.ownerSignIn)
            putDouble("remainingMs", (it.expires - SystemClock.elapsedRealtime()).toDouble())
        }
    }

    @Synchronized fun dismiss(handle: String) {
        if (entry?.handle == handle) entry = null
    }

    @Synchronized fun consume(input: String): PairingInvitation {
        if (!input.startsWith("review:")) {
            entry = null
            return PairingInvitation.parse(input)
        }
        val reviewed = requireNotNull(current())
        require(input == reviewed.handle)
        entry = null
        return reviewed.invitation
    }
}
