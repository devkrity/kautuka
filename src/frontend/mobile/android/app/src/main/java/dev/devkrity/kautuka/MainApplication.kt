package dev.devkrity.kautuka

import android.app.Application
import com.facebook.react.PackageList
import com.facebook.react.ReactApplication
import com.facebook.react.ReactHost
import com.facebook.react.ReactNativeApplicationEntryPoint.loadReactNative
import com.facebook.react.defaults.DefaultReactHost.getDefaultReactHost

internal fun applyTheme(mode: String?) {
  androidx.appcompat.app.AppCompatDelegate.setDefaultNightMode(when (mode) {
    "Dark" -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_YES
    "Light" -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_NO
    else -> androidx.appcompat.app.AppCompatDelegate.MODE_NIGHT_FOLLOW_SYSTEM
  })
}

class MainApplication : Application(), ReactApplication {

  override val reactHost: ReactHost by lazy {
    getDefaultReactHost(
      context = applicationContext,
      useDevSupport = false,
      packageList =
        PackageList(this).packages.apply {
          // Packages that cannot be autolinked yet can be added manually here, for example:
          add(KautukaPackage())
        },
    )
  }

  override fun onCreate() {
    super.onCreate()
    applyTheme(getSharedPreferences("privacy", MODE_PRIVATE).getString("theme", "System"))
    loadReactNative(this)
  }
}
