package dev.devkrity.kautuka

import android.content.Intent
import android.os.Bundle
import android.view.WindowManager

class VisualAsk : AskKautuka() {
  override val destination = VisualActivity::class.java
}

class VisualActivity : MainActivity() {
  override fun getMainComponentName() = "KautukaVisual"

  override fun showSelection(dialog: android.app.Dialog) = dialog.show()

  // Exercise the production Android handoff using only synthetic input.
  private fun fixture(source: Intent): Intent {
    val safe = Intent(this, VisualActivity::class.java)
    when (source.action) {
      Intent.ACTION_ASSIST -> safe.action = Intent.ACTION_ASSIST
      Intent.ACTION_PROCESS_TEXT, Intent.ACTION_SEND -> {
        safe.action = source.action
        safe.type = "text/plain"
        val sample = sharedText(source)?.takeIf { it == "simple" || it == "Sample" }
        safe.putExtra(if (source.action == Intent.ACTION_SEND) Intent.EXTRA_TEXT else Intent.EXTRA_PROCESS_TEXT,
          sample ?: "Can we move the delivery to Friday?")
      }
    }
    return safe
  }

  override fun onCreate(savedInstanceState: Bundle?) {
    check(packageName == "dev.devkrity.kautuka.visual")
    getSharedPreferences("installation", MODE_PRIVATE).edit().putString("id", "visual").apply()
    intent = fixture(intent)
    super.onCreate(savedInstanceState)
    window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
  }

  private var streamPage = false
  private var playback: StreamPlayback? = null

  override fun onDestroy() {
    playback?.stop()
    super.onDestroy()
  }

  override fun onNewIntent(intent: Intent) {
    intent.getStringExtra("playback")?.let {
      if (!streamPage || playback != null) return
      playback = StreamPlayback(this).also { probe -> probe.start(it) }
      return
    }
    playback?.stop()
    playback = null
    streamPage = intent.getStringExtra("page") == "stream"
    val ask = intent.getStringExtra("page") == "ask"
    super.onNewIntent(fixture(if (ask) Intent(Intent.ACTION_SEND) else intent))
    if (ask) return
    intent.getStringExtra("page")?.let {
      (application as MainApplication).reactHost.currentReactContext?.emitDeviceEvent("VisualPage", it)
    }
  }
}
