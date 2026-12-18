package dev.devkrity.kautuka

import android.app.Dialog
import android.content.Intent
import android.view.WindowManager
import android.widget.Button
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import com.facebook.react.bridge.Promise
import android.widget.Toast
import com.facebook.react.ReactActivity
import com.facebook.react.ReactActivityDelegate
import com.facebook.react.defaults.DefaultReactActivityDelegate

open class MainActivity : ReactActivity() {

  private val preferences by lazy { getSharedPreferences("privacy", MODE_PRIVATE) }
  private var shield: Dialog? = null
  private var prompting = false
  private var changing: Promise? = null
  private var visible = false
  private val methods = BiometricManager.Authenticators.BIOMETRIC_WEAK or
      BiometricManager.Authenticators.DEVICE_CREDENTIAL

  override fun onStart() {
    super.onStart()
    visible = true
    if (preferences.getBoolean("lock", false)) {
      cover()
      authenticate()
    }
  }

  private var selection: Dialog? = null

  protected open fun showSelection(dialog: Dialog) {
    dialog.window?.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
    dialog.show()
  }

  fun choose(title: String, labels: Array<String>, current: Int, promise: Promise) {
    if (!visible || shield != null || selection != null) {
      promise.resolve(null)
      return
    }
    var chosen: Int? = null
    selection = androidx.appcompat.app.AlertDialog.Builder(this)
      .setTitle(title)
      .setSingleChoiceItems(labels, current) { dialog, index ->
        chosen = index
        dialog.dismiss()
      }
      .setNegativeButton(android.R.string.cancel, null)
      .setOnDismissListener { selection = null; promise.resolve(chosen) }
      .create().also(::showSelection)
  }

  override fun onStop() {
    selection?.dismiss()
    visible = false
    if (preferences.getBoolean("lock", false)) cover()
    super.onStop()
  }

  override fun onDestroy() {
    shield?.dismiss()
    shield = null
    changing?.resolve(false)
    changing = null
    super.onDestroy()
  }

  private fun cover() {
    if (shield != null || isFinishing || isDestroyed) return
    shield = Dialog(this, android.R.style.Theme_DeviceDefault_NoActionBar_Fullscreen).apply {
      window?.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
      setCancelable(false)
      setContentView(Button(this@MainActivity).apply {
        text = "Unlock Kautuka"
        filterTouchesWhenObscured = true
        setOnClickListener { authenticate() }
      })
      show()
    }
  }

  fun changeLock(promise: Promise) {
    if (!visible || prompting || shield != null ||
        BiometricManager.from(this).canAuthenticate(methods) != BiometricManager.BIOMETRIC_SUCCESS) {
      promise.resolve(false)
      return
    }
    changing = promise
    authenticate()
  }

  private fun authenticate() {
    if (prompting || !visible) return
    prompting = true
    val callback = object : BiometricPrompt.AuthenticationCallback() {
      override fun onAuthenticationError(code: Int, message: CharSequence) {
        prompting = false
        changing?.resolve(false)
        changing = null
      }
      override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
        prompting = false
        if (changing != null) {
          val enabled = !preferences.getBoolean("lock", false)
          changing?.resolve(preferences.edit().putBoolean("lock", enabled).commit())
          changing = null
        }
        if (visible) {
          shield?.dismiss()
          shield = null
          signalAsk()
        }
      }
    }
    val prompt = BiometricPrompt(this, ContextCompat.getMainExecutor(this), callback)
    prompt.authenticate(BiometricPrompt.PromptInfo.Builder()
      .setTitle("Verify to access Kautuka")
      .setAllowedAuthenticators(methods).build())
  }

  override fun onCreate(savedInstanceState: android.os.Bundle?) {
    window.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
    val incoming = intent
    setIntent(cleanIntent())
    super.onCreate(savedInstanceState)
    window.decorView.filterTouchesWhenObscured = true
    if (savedInstanceState == null || incoming.action == Intent.ACTION_VIEW) review(incoming)
  }

  override fun onNewIntent(intent: Intent) {
    val clean = cleanIntent()
    setIntent(clean)
    super.onNewIntent(clean)
    review(intent)
  }

  // Keep untrusted extras and the raw URI out of React Native Linking and task re-entry.
  private fun cleanIntent() = Intent(this, MainActivity::class.java).setAction(Intent.ACTION_MAIN)

  // A shortcut never reads the foreground screen. Only explicit plain-text
  // sharing can populate a draft. Keep this transient and behind the lock.
  private var pendingAsk: Pair<String, String>? = null

  fun takeAsk(): String? {
    if (!visible || shield != null) return null
    val request = pendingAsk ?: return null
    pendingAsk = null
    return request.second.takeIf {
      getSharedPreferences("installation", MODE_PRIVATE).getString("id", null) == request.first
    }
  }

  private fun signalAsk() {
    if (pendingAsk != null && visible && shield == null)
      (application as MainApplication).reactHost.currentReactContext?.emitDeviceEvent("KautukaAsk", null)
  }

  override fun onResume() {
    super.onResume()
    signalAsk()
  }

  private fun review(incoming: Intent) {
    if (incoming.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
    if (incoming.action in listOf(Intent.ACTION_ASSIST, Intent.ACTION_PROCESS_TEXT, Intent.ACTION_SEND)) {
      val state = getSharedPreferences("installation", MODE_PRIVATE)
      val id = state.getString("id", null)
      if (id == null || state.contains("pendingCode")) {
        Toast.makeText(this, "Pair this phone before using Ask Kautuka.", Toast.LENGTH_SHORT).show()
        return
      }
      val text = if (incoming.action == Intent.ACTION_ASSIST) "" else {
        if (incoming.type != "text/plain") return
        val key = if (incoming.action == Intent.ACTION_PROCESS_TEXT) Intent.EXTRA_PROCESS_TEXT else Intent.EXTRA_TEXT
        val shared = runCatching { incoming.getCharSequenceExtra(key)?.toString() }.getOrNull()
        if (shared.isNullOrBlank() || shared.length > 16000) {
          Toast.makeText(this, "Select between 1 and 16,000 characters.", Toast.LENGTH_SHORT).show()
          return
        }
        shared
      }
      pendingAsk = id to text
      signalAsk()
      return
    }
    if (incoming.action != Intent.ACTION_VIEW) return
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
