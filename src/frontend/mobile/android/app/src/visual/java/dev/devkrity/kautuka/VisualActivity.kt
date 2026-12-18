package dev.devkrity.kautuka

import android.content.Intent
import android.os.Bundle
import android.view.WindowManager

class VisualActivity : MainActivity() {
  override fun getMainComponentName() = "KautukaVisual"

  override fun showSelection(dialog: android.app.Dialog) = dialog.show()

  override fun onCreate(savedInstanceState: Bundle?) {
    check(packageName == "dev.devkrity.kautuka.visual")
    intent = Intent(this, VisualActivity::class.java)
    super.onCreate(savedInstanceState)
    window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
  }

  override fun onNewIntent(intent: Intent) {
    super.onNewIntent(Intent(this, VisualActivity::class.java))
    intent.getStringExtra("page")?.let {
      (application as MainApplication).reactHost.currentReactContext?.emitDeviceEvent("VisualPage", it)
    }
  }
}
