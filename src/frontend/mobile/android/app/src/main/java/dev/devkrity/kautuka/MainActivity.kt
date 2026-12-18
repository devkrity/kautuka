package dev.devkrity.kautuka

import android.content.Intent
import android.widget.Toast
import com.facebook.react.ReactActivity
import com.facebook.react.ReactActivityDelegate
import com.facebook.react.defaults.DefaultReactActivityDelegate

class MainActivity : ReactActivity() {

  override fun onCreate(savedInstanceState: android.os.Bundle?) {
    window.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
    val incoming = intent
    setIntent(cleanIntent())
    super.onCreate(savedInstanceState)
    window.decorView.filterTouchesWhenObscured = true
    review(incoming)
  }

  override fun onNewIntent(intent: Intent) {
    val clean = cleanIntent()
    setIntent(clean)
    super.onNewIntent(clean)
    review(intent)
  }

  // Keep untrusted extras and the raw URI out of React Native Linking and task re-entry.
  private fun cleanIntent() = Intent(this, MainActivity::class.java).setAction(Intent.ACTION_MAIN)

  private fun review(incoming: Intent) {
    if (incoming.action != Intent.ACTION_VIEW ||
        incoming.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
    val message = when {
      getSharedPreferences("installation", MODE_PRIVATE).contains("id") ->
        "This phone is already connected or waiting for approval."
      else -> {
        val invitation = runCatching {
          require(incoming.type == null && incoming.selector == null && incoming.clipData == null)
          require(incoming.flags and (Intent.FLAG_GRANT_READ_URI_PERMISSION or
              Intent.FLAG_GRANT_WRITE_URI_PERMISSION) == 0)
          PairingInvitation.parse(requireNotNull(incoming.dataString))
        }.getOrNull()
        when {
          invitation == null -> "Invalid invitation. Ask for a new code or scan the QR code."
          !InvitationReview.offer(invitation) -> "Finish reviewing the first invitation before opening another."
          else -> {
            (application as MainApplication).reactHost.currentReactContext
                ?.emitDeviceEvent("KautukaInvitation", null)
            return
          }
        }
      }
    }
    Toast.makeText(this, message, Toast.LENGTH_LONG).show()
  }

  /**
   * Returns the name of the main component registered from JavaScript. This is used to schedule
   * rendering of the component.
   */
  override fun getMainComponentName(): String = "Kautuka"

  /**
   * Returns the instance of the [ReactActivityDelegate].
   */
  override fun createReactActivityDelegate(): ReactActivityDelegate =
      DefaultReactActivityDelegate(this, mainComponentName)
}
