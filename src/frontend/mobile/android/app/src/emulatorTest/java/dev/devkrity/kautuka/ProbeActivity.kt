package dev.devkrity.kautuka

import android.os.Bundle
import android.util.Log
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.TextView

// Disposable fixture accounts only. The comparison prompt requests a single
// paragraph beginning with Orbit. Never record the generated answer.
class ProbeActivity : MainActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        check(packageName == "dev.devkrity.kautuka.fixture")
        super.onCreate(savedInstanceState)
        window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
        var seen = 0
        fun inspect(view: View) {
            // Fabric can draw non-selectable text without exposing a TextView.
            // Read the fixture-only prefix length on the containing native view.
            val count = (view.tag as? String)?.takeIf { it.startsWith("stream-prefix-") }
                ?.substringAfterLast('-')?.toIntOrNull()
            if (count != null && count > seen) {
                seen = count
                Log.i("NaradProbe", "draw $seen ${System.currentTimeMillis()}")
            }
            if (view is TextView) {
                val text = (view.layout?.text ?: view.text).trimStart()
                if (text.indexOf("Orbit") in 0..12 && text.length > seen) {
                    seen = text.length
                    Log.i("NaradProbe", "draw $seen ${System.currentTimeMillis()}")
                }
            } else if (view is ViewGroup) {
                for (i in 0 until view.childCount) inspect(view.getChildAt(i))
            }
        }
        window.decorView.viewTreeObserver.addOnDrawListener { inspect(window.decorView) }
    }
}
