package dev.devkrity.kautuka

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.provider.OpenableColumns
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import com.facebook.react.ReactPackage
import com.facebook.react.bridge.*
import com.facebook.react.uimanager.ViewManager
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.RandomAccessFile
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.Signature
import java.security.spec.ECGenParameterSpec
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import mobiletransport.*
import org.json.JSONObject

class KautukaPackage : ReactPackage {
    override fun createNativeModules(context: ReactApplicationContext): List<NativeModule> = listOf(KautukaModule(context))
    override fun createViewManagers(context: ReactApplicationContext): List<ViewManager<*, *>> = emptyList()
}

private const val alias = "kautuka-phone-v1"
private const val cacheAlias = "kautuka-public-chat-v1"
private const val maxBody = 32 * 1024 * 1024
private const val picker = 4128
private data class FileRequest(val promise: Promise, val path: String, val upload: Boolean, val node: Transport?)

private class KautukaModule(private val app: ReactApplicationContext) : ReactContextBaseJavaModule(app) {
    override fun getConstants(): MutableMap<String, Any> =
        mutableMapOf("streamDiagnostics" to (BuildConfig.BUILD_TYPE == "emulatorTest"))

    @ReactMethod fun streamTiming(sequence: Double, timestamp: Double) {
        if (BuildConfig.BUILD_TYPE == "emulatorTest")
            android.util.Log.i("NaradProbe", "apply ${sequence.toLong()} ${timestamp.toLong()}")
    }

    override fun getName() = "Kautuka"
    private val executor = Executors.newFixedThreadPool(8)
    private val state = app.getSharedPreferences("installation", 0)
    private val vault get() = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    private val watches = ConcurrentHashMap<String, Request>()
    @Volatile private var client: Transport? = null
    @Volatile private var chatCache: ChatCache? = null
    private val chatDirectory get() = File(app.noBackupFilesDir, "public-chat-v1")
    private var pending: FileRequest? = null

    private fun async(promise: Promise, operation: () -> Any?) {
        executor.execute {
            try { promise.resolve(operation()) }
            catch (_: Exception) { promise.reject("KAUTUKA", "Unable to complete this operation.") }
        }
    }

    private fun chatKey(create: Boolean): SecretKey? {
        val existing = vault.getKey(cacheAlias, null) as? SecretKey
        if (existing != null || !create) return existing
        val parameters = KeyGenParameterSpec.Builder(cacheAlias,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .setRandomizedEncryptionRequired(true)
            .build()
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
            init(parameters)
            generateKey()
        }
    }

    // Invoked with the installation lock held. Invalidate queued reads and writes
    // before deleting the key, even when device storage is temporarily unavailable.
    private fun clearChatCache() {
        chatCache = null
        runCatching { vault.deleteEntry(cacheAlias) }
        runCatching { chatDirectory.listFiles()?.forEach { it.delete() } }
    }

    @ReactMethod fun readChatCache(owner: String, agent: String, session: String, promise: Promise) {
        val access = chatCache
        async(promise) {
            synchronized(state) {
                if (access == null || access !== chatCache || access.owner != owner || client == null)
                    return@synchronized null
                val entry = access.read(agent, session) ?: return@synchronized null
                Arguments.createMap().apply {
                    putString("revision", entry.revision)
                    putString("payload", entry.payload)
                }
            }
        }
    }

    @ReactMethod fun writeChatCache(owner: String, agent: String, session: String,
                                    revision: String, payload: String, promise: Promise) {
        val access = chatCache
        async(promise) {
            synchronized(state) {
                if (access != null && access === chatCache && access.owner == owner && client != null)
                    access.write(agent, session, revision, payload)
                null
            }
        }
    }

    private val privacy = app.getSharedPreferences("privacy", android.content.Context.MODE_PRIVATE)
    private val notifications = app.getSystemService(android.app.NotificationManager::class.java)
    private val handler = android.os.Handler(android.os.Looper.getMainLooper())
    private val tick = object : Runnable {
        override fun run() {
            if (!privacy.getBoolean("alerts", false) || !app.hasActiveReactInstance()) return
            app.emitDeviceEvent("KautukaBackground", null)
            handler.postDelayed(this, 45000)
        }
    }

    @ReactMethod fun privacySettings(promise: Promise) {
        promise.resolve(Arguments.createMap().apply {
            putString("theme", privacy.getString("theme", "System"))
            putBoolean("lock", privacy.getBoolean("lock", false))
            putBoolean("connectionAlerts", privacy.getBoolean("connectionAlerts", false))
            putBoolean("alerts", privacy.getBoolean("alerts", false) && notifications.areNotificationsEnabled())
        })
    }

    @ReactMethod fun setTheme(mode: String, promise: Promise) {
        if (mode !in setOf("System", "Light", "Dark")) {
            promise.reject("theme", "Invalid theme")
            return
        }
        privacy.edit().putString("theme", mode).apply()
        app.runOnUiQueueThread {
            applyTheme(mode)
            promise.resolve(null)
        }
    }

    @ReactMethod fun choose(title: String, labels: ReadableArray, current: Int, promise: Promise) {
        val choices = Array(labels.size()) { labels.getString(it).orEmpty() }
        app.runOnUiQueueThread {
            val activity = app.currentActivity as? MainActivity
            if (activity == null || activity.isFinishing || activity.isDestroyed) promise.resolve(null)
            else activity.choose(title, choices, current, promise)
        }
    }

    @ReactMethod fun changeLock(promise: Promise) {
        app.runOnUiQueueThread {
            (app.currentActivity as? MainActivity)?.changeLock(promise) ?: promise.resolve(false)
        }
    }

    @ReactMethod fun alerts(enabled: Boolean) {
        privacy.edit().putBoolean("alerts", enabled).apply()
        if (!enabled) {
            handler.removeCallbacks(tick)
            notifications.cancelAll()
        }
    }

    @ReactMethod fun connectionAlerts(enabled: Boolean) {
        privacy.edit().putBoolean("connectionAlerts", enabled).apply()
        if (!enabled) notifications.cancel(3)
    }

    @ReactMethod fun background(enabled: Boolean) {
        handler.removeCallbacks(tick)
        if (enabled && privacy.getBoolean("alerts", false)) handler.postDelayed(tick, 15000)
        if (!enabled) notifications.cancelAll()
    }

    @ReactMethod fun notifyEvent(kind: String) {
        if (!privacy.getBoolean("alerts", false) || !notifications.areNotificationsEnabled()) return
        val (id, text) = when (kind) {
            "run.finished" -> 1 to "A response is ready."
            "run.error" -> 1 to "A run failed. Open the conversation for details."
            "run.cancelled" -> 1 to "A run stopped."
            "review" -> 2 to "A request is waiting for review."
            "offline" -> {
                if (!privacy.getBoolean("connectionAlerts", false)) return
                3 to "Kautuka has been unreachable for over a minute."
            }
            "revoked" -> 3 to "This phone no longer has access."
            "online" -> { notifications.cancel(3); return }
            else -> return
        }
        val channel = "activity"
        if (android.os.Build.VERSION.SDK_INT >= 26) notifications.createNotificationChannel(
            android.app.NotificationChannel(channel, "Kautuka activity", android.app.NotificationManager.IMPORTANCE_DEFAULT))
        val open = android.app.PendingIntent.getActivity(app, 0, android.content.Intent(app, MainActivity::class.java),
            android.app.PendingIntent.FLAG_IMMUTABLE or android.app.PendingIntent.FLAG_UPDATE_CURRENT)
        val notification = androidx.core.app.NotificationCompat.Builder(app, channel)
            .setSmallIcon(android.R.drawable.stat_notify_chat).setContentTitle("Kautuka")
            .setContentText(text).setContentIntent(open).setAutoCancel(true)
            .setVisibility(androidx.core.app.NotificationCompat.VISIBILITY_PRIVATE).build()
        runCatching { notifications.notify(id, notification) }
    }

    @ReactMethod fun copyText(text: String) {
        val clip = android.content.ClipData.newPlainText("Kautuka", text)
        if (android.os.Build.VERSION.SDK_INT >= 33) {
            clip.description.extras = android.os.PersistableBundle().apply {
                putBoolean(android.content.ClipDescription.EXTRA_IS_SENSITIVE, true)
            }
        }
        val copied = runCatching {
            app.getSystemService(android.content.ClipboardManager::class.java).setPrimaryClip(clip)
        }.isSuccess
        if (!copied || android.os.Build.VERSION.SDK_INT < 33) app.runOnUiQueueThread {
            android.widget.Toast.makeText(app, if (copied) "Copied" else "Could not copy", android.widget.Toast.LENGTH_SHORT).show()
        }
    }

    // Match NaradIntentRequestHandler.BuildTurnId so queue and journal echoes
    // can replace a local send even when identical prompts are submitted twice.
    @ReactMethod fun turnId(owner: String, agent: String, session: String, request: String, promise: Promise) {
        val key = listOf(owner, agent, session).joinToString("") { "${it.length}:$it" } + request
        val bytes = java.security.MessageDigest.getInstance("SHA-256").digest(key.toByteArray())
        promise.resolve(bytes.take(16).joinToString("") { "%02x".format(it) })
    }

    @ReactMethod fun requestId(promise: Promise) = promise.resolve(UUID.randomUUID().toString())

    @ReactMethod fun scanInvitation(promise: Promise) {
        val activity = app.currentActivity ?: return promise.reject("NO_ACTIVITY", "Open the app to scan.")
        activity.runOnUiThread {
            GmsBarcodeScanning.getClient(activity).startScan()
                .addOnSuccessListener { promise.resolve(it.rawValue) }
                .addOnCanceledListener { promise.resolve("") }
                .addOnFailureListener { promise.reject("SCAN", "Scanner unavailable. Paste an invitation instead.") }
        }
    }

    private fun connect(id: String, peer: String, key: String, certificate: String, ownerSignIn: Boolean = false): Transport {
        require(id.matches(Regex("[a-f0-9]{32}")))
        val folder = File(app.noBackupFilesDir, "network-$id")
        val store = vault
        val priv = store.getKey(alias, null) as PrivateKey
        val signer = Signer { digest ->
            Signature.getInstance("NONEwithECDSA").run {
                initSign(priv)
                update(digest)
                sign()
            }
        }
        Mobiletransport.registerInterfaces {
            val rows = org.json.JSONArray()
            runCatching {
                java.net.NetworkInterface.getNetworkInterfaces()?.asSequence()?.forEach { nic ->
                    runCatching {
                        if (nic.isUp) {
                            val addresses = nic.interfaceAddresses.mapNotNull { address ->
                                address.address.hostAddress?.substringBefore('%')?.let { "$it/${address.networkPrefixLength}" }
                            }
                            rows.put(JSONObject().put("name", nic.name).put("index", nic.index)
                                .put("mtu", nic.mtu).put("loopback", nic.isLoopback)
                                .put("addresses", org.json.JSONArray(addresses)))
                        }
                    }
                }
            }
            rows.toString()
        }
        val browser = if (ownerSignIn) Browser { address ->
            val activity = app.currentActivity ?: return@Browser false
            runCatching {
                val uri = Uri.parse(address)
                require(uri.scheme == "https" && uri.authority == "login.tailscale.com")
                activity.startActivity(Intent(Intent.ACTION_VIEW, uri).addCategory(Intent.CATEGORY_BROWSABLE))
            }.isSuccess
        } else null
        return Mobiletransport.newTransport(folder.absolutePath, peer, key, Base64.decode(certificate, Base64.DEFAULT),
            store.getCertificate(alias).encoded, signer, browser)
    }

    @ReactMethod fun takeAsk(promise: Promise) {
        app.runOnUiQueueThread {
            val text = (app.currentActivity as? MainActivity)?.takeAsk()
            promise.resolve(text?.let {
                Arguments.createMap().apply {
                    putString("text", it)
                    putString("pairing", state.getString("id", null))
                    putString("agent", state.getString("askAgent", null))
                    putString("session", state.getString("askSession", null))
                }
            })
        }
    }

    // Stored with the pairing, so disconnect clears the preference as well.
    @ReactMethod fun rememberAsk(pairing: String?, agent: String, session: String) {
        synchronized(state) {
            val current = state.getString("id", null) ?: return
            if (pairing == null || current == pairing) {
                state.edit().putString("askAgent", agent).putString("askSession", session).apply()
            }
        }
    }

    @ReactMethod fun invitationReview(promise: Promise) {
        promise.resolve(if (state.contains("id")) null else InvitationReview.summary())
    }

    @ReactMethod fun dismissInvitation(handle: String) = InvitationReview.dismiss(handle)

    @ReactMethod fun pair(link: String, promise: Promise) = async(promise) {
        synchronized(state) {
            require(client == null && !state.contains("id"))
            clearChatCache()
            val invitation = InvitationReview.consume(link)
            val id = invitation.id
            val peer = invitation.peer
            val cert = invitation.certificate
            val ownerSignIn = invitation.ownerSignIn
            val key = invitation.key
            val spec = KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY)
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256).build()
            KeyPairGenerator.getInstance("EC", "AndroidKeyStore").apply { initialize(spec) }.generateKeyPair()
            var node: Transport? = null
            try {
                node = connect(id, peer, key, cert, ownerSignIn)
                val body = JSONObject().put("id", id).put("secret", invitation.secret)
                    .put("label", android.os.Build.MODEL.take(64)).toString()
                val (status, data) = perform(node, "POST", "/api/remote/claim", body.toByteArray())
                require(status == 200)
                val code = JSONObject(String(data, Charsets.UTF_8)).getString("code")
                check(state.edit().putString("id", id).putString("peer", peer).putString("certificate", cert)
                    .putString("pendingCode", code).putLong("claimExpires", System.currentTimeMillis() + 300000L).commit())
                client = node
                code
            } catch (error: Exception) {
                runCatching { node?.close() }
                state.edit().clear().commit()
                vault.deleteEntry(alias)
                File(app.noBackupFilesDir, "network-$id").deleteRecursively()
                throw error
            }
        }
    }

    @ReactMethod fun restore(promise: Promise) = async(promise) {
        synchronized(state) {
            val id = state.getString("id", null) ?: return@synchronized false
            if (client == null) client = connect(id, state.getString("peer", "")!!, "", state.getString("certificate", "")!!)
            true
        }
    }

    @ReactMethod fun pendingCode(promise: Promise) {
        val code = if (state.getLong("claimExpires", 0L) > System.currentTimeMillis())
            state.getString("pendingCode", null) else null
        promise.resolve(code)
    }

    @ReactMethod fun disconnect(promise: Promise) = async(promise) {
        alerts(false)
        synchronized(state) {
            clearChatCache()
            val id = state.getString("id", null)
            watches.values.forEach { it.cancel() }
            client?.close()
            client = null
            vault.deleteEntry(alias)
            check(state.edit().clear().commit())
            if (id != null && id.matches(Regex("[a-f0-9]{32}"))) {
                File(app.noBackupFilesDir, "network-$id").deleteRecursively()
            }
            null
        }
    }

    private fun perform(node: Transport, method: String, path: String, body: ByteArray,
                        type: String = "application/json"): Pair<Int, ByteArray> {
        return collect(node.request(method, path, type, body))
    }

    private fun collect(req: Request, limit: Int = maxBody): Pair<Int, ByteArray> {
        var status = 0
        val output = ByteArrayOutputStream()
        req.run(object : Sink {
            override fun headers(code: Long, contentType: String) { status = code.toInt() }
            override fun chunk(data: ByteArray) {
                check(output.size() + data.size <= limit)
                output.write(data)
            }
        })
        return status to output.toByteArray()
    }

    @ReactMethod fun request(method: String, path: String, body: String, promise: Promise) = async(promise) {
        val node = checkNotNull(client)
        val (status, response) = perform(node, method, path, body.toByteArray())
        if (status == 401 || (method == "GET" && path == "/api/auth/me")) synchronized(state) {
            check(client === node)
            val owner = if (status == 200)
                (JSONObject(String(response, Charsets.UTF_8)).opt("id") as? String)?.takeIf { it.isNotBlank() }
                else null
            if (owner == null || (chatCache != null && chatCache?.owner != owner)) clearChatCache()
            if (owner != null) {
                if (state.contains("pendingCode")) state.edit().remove("pendingCode").remove("claimExpires").apply()
                if (chatCache == null) chatCache = ChatCache(chatDirectory,
                    checkNotNull(state.getString("certificate", null)), checkNotNull(state.getString("id", null)), owner, ::chatKey)
            }
        }
        Arguments.createMap().apply {
            putInt("status", status)
            putString("body", String(response, Charsets.UTF_8))
        }
    }

    @ReactMethod fun saveMemoryPreferences(path: String, version: String, body: String, promise: Promise) = async(promise) {
        val request = checkNotNull(client).saveMemoryPreferences(path, version, body.toByteArray())
        collect(request).first
    }

    @ReactMethod fun stop(streamId: String) { watches.remove(streamId)?.cancel() }

    @ReactMethod fun watch(path: String, streamId: String, promise: Promise) = async(promise) {
        require(path.startsWith("/api/narad/v1/") && watches.size < 4)
        val req = checkNotNull(client).request("GET", path, "", ByteArray(0))
        val line = ByteArrayOutputStream()
        val event = StringBuilder()
        watches.put(streamId, req)?.cancel()
        try {
            req.run(object : Sink {
                override fun headers(status: Long, contentType: String) {
                    check(status == 200L && contentType.startsWith("text/event-stream"))
                }
                override fun chunk(bytes: ByteArray) {
                    for (b in bytes) {
                        check(line.size() + event.length < 4 * 1024 * 1024)
                        if (b.toInt() != 10) { line.write(b.toInt()); continue }
                        val text = line.toString("UTF-8").trimEnd('\r')
                        line.reset()
                        if (text.startsWith("data:")) event.append(text.substring(5).removePrefix(" ")).append('\n')
                        if (text.isEmpty() && event.isNotEmpty()) {
                            val payload = Arguments.createMap()
                            payload.putString("streamId", streamId)
                            if (BuildConfig.BUILD_TYPE == "emulatorTest") {
                                val sequence = runCatching { JSONObject(event.toString()).optLong("sessionSequence") }.getOrNull()
                                if (sequence != null && sequence > 0)
                                    android.util.Log.i("NaradProbe", "recv $sequence ${System.currentTimeMillis()}")
                            }
                            payload.putString("data", event.toString().trimEnd('\n'))
                            app.emitDeviceEvent("KautukaEvent", payload)
                            event.clear()
                        }
                    }
                }
            })
        } finally { watches.remove(streamId, req) }
        null
    }

    private fun pick(request: FileRequest, name: String?) {
        val activity = app.currentActivity ?: return request.promise.reject("FILE", "Open the app to choose a file.")
        activity.runOnUiThread {
            if (pending != null) { request.promise.reject("BUSY", "Finish selecting the previous file."); return@runOnUiThread }
            pending = request
            val intent = Intent(if (request.upload) Intent.ACTION_OPEN_DOCUMENT else Intent.ACTION_CREATE_DOCUMENT)
                .addCategory(Intent.CATEGORY_OPENABLE).setType(if (request.upload) "*/*" else "application/octet-stream")
            if (name != null) intent.putExtra(Intent.EXTRA_TITLE, name.substringAfterLast('/'))
            try { activity.startActivityForResult(intent, picker) }
            catch (_: Exception) { pending = null; request.promise.reject("FILE", "File picker unavailable.") }
        }
    }

    @ReactMethod fun upload(path: String, promise: Promise) = pick(FileRequest(promise, path, true, client), null)
    @ReactMethod fun download(path: String, name: String, promise: Promise) = pick(FileRequest(promise, path, false, client), name)

    private fun downloadTo(node: Transport, path: String, uri: Uri) {
        // Unlink before writing so no attachment remains in the cache after a crash.
        // Keep the selected destination empty until the authenticated response finishes.
        val temp = File.createTempFile("transfer-", ".part", app.cacheDir)
        RandomAccessFile(temp, "rw").use { file ->
            check(temp.delete())
            var accepted = false
            node.request("GET", path, "", ByteArray(0)).run(object : Sink {
                override fun headers(code: Long, contentType: String) { accepted = code == 200L }
                override fun chunk(data: ByteArray) {
                    check(accepted && file.filePointer + data.size <= maxBody)
                    file.write(data)
                }
            })
            check(accepted && client === node)
            file.seek(0)
            checkNotNull(app.contentResolver.openOutputStream(uri, "wt")).use { output ->
                val buffer = ByteArray(32768)
                while (true) {
                    val n = file.read(buffer)
                    if (n < 0) break
                    output.write(buffer, 0, n)
                }
            }
        }
    }

    private val listener = object : BaseActivityEventListener() {
        override fun onActivityResult(activity: Activity, requestCode: Int, resultCode: Int, data: Intent?) {
            if (requestCode != picker) return
            val item = pending ?: return
            pending = null
            val uri = data?.data
            if (resultCode != Activity.RESULT_OK || uri == null) { item.promise.resolve(null); return }
            async(item.promise) {
                require(uri.scheme == "content")
                val node = checkNotNull(item.node)
                check(client === node)
                val resolver = app.contentResolver
                if (item.upload) {
                    val filename = resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                        if (it.moveToFirst()) it.getString(0) else null
                    }?.replace(Regex("[^a-zA-Z0-9._ -]"), "_") ?: "attachment"
                    val boundary = UUID.randomUUID().toString()
                    val prefix = "--$boundary\r\nContent-Disposition: form-data; name=\"origin\"\r\n\r\nuserUpload\r\n" +
                        "--$boundary\r\nContent-Disposition: form-data; name=\"disposition\"\r\n\r\ndownload\r\n" +
                        "--$boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"$filename\"\r\nContent-Type: application/octet-stream\r\n\r\n"
                    val (status, response) = checkNotNull(resolver.openInputStream(uri)).use { input ->
                        val buffer = ByteArray(32768)
                        val source = UploadSource {
                            val n = input.read(buffer)
                            check(n != 0)
                            if (n < 0) ByteArray(0) else buffer.copyOf(n)
                        }
                        collect(node.upload(item.path, "multipart/form-data; boundary=$boundary",
                            prefix, "\r\n--$boundary--\r\n", source), 1024 * 1024)
                    }
                    check(status in 200..299)
                    String(response, Charsets.UTF_8)
                } else {
                    downloadTo(node, item.path, uri)
                    null
                }
            }
        }
    }

    init { app.addActivityEventListener(listener) }

    override fun invalidate() {
        synchronized(state) {
            chatCache = null
            client?.close()
            client = null
        }
        app.removeActivityEventListener(listener)
        watches.values.forEach { it.cancel() }
        executor.shutdownNow()
        super.invalidate()
    }
}
