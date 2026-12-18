package dev.devkrity.kautuka

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.widget.Toast

// PROCESS_TEXT is started for a result by Android's selection toolbar.
// Complete that request without editing the source text. Only the canonical
// launcher activity owns the React workspace, including on a warm launch.
open class AskKautuka : Activity() {
    protected open val destination: Class<out MainActivity> = MainActivity::class.java

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setResult(RESULT_CANCELED)
        try {
            if (savedInstanceState != null || intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
            val text = sharedText(intent)
            if (text == null) {
                Toast.makeText(this, "Select between 1 and 16,000 characters.", Toast.LENGTH_SHORT).show()
                return
            }
            startActivity(Intent(this, destination).apply {
                action = Intent.ACTION_SEND
                type = "text/plain"
                putExtra(Intent.EXTRA_TEXT, text)
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            })
        } finally {
            finish()
        }
    }
}

internal fun sharedText(source: Intent): String? {
    if (source.type?.substringBefore(';')?.trim()?.equals("text/plain", ignoreCase = true) != true) return null
    val key = when (source.action) {
        Intent.ACTION_PROCESS_TEXT -> Intent.EXTRA_PROCESS_TEXT
        Intent.ACTION_SEND -> Intent.EXTRA_TEXT
        else -> return null
    }
    return runCatching { source.getCharSequenceExtra(key)?.toString() }.getOrNull()
        ?.takeIf { it.isNotBlank() && it.length <= 16000 }
}
