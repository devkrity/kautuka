package dev.devkrity.kautuka

import android.os.SystemClock
import android.util.Log
import android.view.View
import android.view.ViewGroup
import android.view.ViewTreeObserver
import android.widget.TextView
import com.facebook.react.bridge.Arguments
import org.json.JSONObject

// Visual APK only. Count distinct synthetic text prefixes at Android draw time.
// Log sequence numbers and timings only, never text or component contents.
internal class StreamPlayback(private val activity: VisualActivity) : ViewTreeObserver.OnDrawListener {
    private val root = activity.window.decorView
    private val marker = Regex("w([0-9]{3})")
    private val start = SystemClock.elapsedRealtime()
    @Volatile private var seen = 0
    private var worker: Thread? = null
    private fun now() = SystemClock.elapsedRealtime() - start

    private fun inspect(view: View) {
        if (view is TextView) {
            val n = marker.findAll(view.text).lastOrNull()?.groupValues?.get(1)?.toInt() ?: return
            if (n > seen) seen = n
        } else if (view is ViewGroup) {
            for (i in 0 until view.childCount) inspect(view.getChildAt(i))
        }
    }

    override fun onDraw() {
        val last = seen
        inspect(root)
        if (seen != last) Log.i("VisualStream", "draw $seen ${now()}")
    }

    fun stop() {
        worker?.interrupt()
        if (root.viewTreeObserver.isAlive) root.viewTreeObserver.removeOnDrawListener(this)
    }

    fun start(spec: String) {
        val essay = spec.startsWith("essay:")
        val gaps = spec.removePrefix("essay:").take(5000).split('_').take(900).map { it.toLongOrNull()?.coerceIn(0, 3000) ?: 50L }
        val context = (activity.application as MainApplication).reactHost.currentReactContext ?: return
        root.viewTreeObserver.addOnDrawListener(this)
        worker = kotlin.concurrent.thread {
            var seq = 0
            fun emit(kind: String, body: JSONObject = JSONObject()) {
                seq++
                val json = body.put("type", kind).put("eventId", "test-$seq").put("sessionId", "0")
                    .put("sessionSequence", seq).put("sequence", seq).put("protocolVersion", "narad/v1")
                    .put("runId", "play").put("rootRunId", "play").put("timestamp", "2026-12-19T01:00:00Z")
                if (kind.startsWith("message.")) json.put("messageId", "streaming-reply")
                context.emitDeviceEvent("KautukaEvent", Arguments.createMap().apply {
                    putString("streamId", "visual-stream")
                    putString("data", json.toString())
                })
            }
            try {
                Log.i("VisualStream", "start ${gaps.size} 0")
                emit("run.started",JSONObject().put("trigger", "user"))
                emit("message.text.started",JSONObject().put("role", "assistant").put("messageScope", "run"))
                val text = StringBuilder()
                var due = 300L
                val reasoning = JSONObject().put("messageId", "streaming-reply").put("reasoningId", "thought")
                if (essay) emit("reasoning.started", JSONObject(reasoning.toString()))
                gaps.forEachIndexed { i, gap ->
                    due += gap
                    Thread.sleep(maxOf(0L, due - now()))
                    if (essay && i < 507) {
                        emit("reasoning.delta", JSONObject(reasoning.toString()).put("delta", "Thinking. "))
                        if (i == 506) emit("reasoning.completed", JSONObject(reasoning.toString()))
                        return@forEachIndexed
                    }
                    val n = i + 1
                    val delta = (if (i % 24 == 0) "\n\n**Update**\n\n" else "") + "w${n.toString().padStart(3, '0')} "
                    val fragment = if (essay) "Example $delta" else delta
                    text.append(fragment)
                    Log.i("VisualStream", "send $n ${now()}")
                    emit("message.text.delta",JSONObject().put("delta", fragment))
                }
                emit("message.text.completed",JSONObject().put("text", text.toString()))
                emit("run.finished")
                Thread.sleep(2000)
                Log.i("VisualStream", "end $seen ${now()}")
                activity.runOnUiThread { stop() }
            } catch (_: InterruptedException) { return@thread }
        }
    }
}
