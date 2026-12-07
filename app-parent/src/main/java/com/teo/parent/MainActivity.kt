package com.teo.parent

import android.content.Intent
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Surface
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.fragment.app.FragmentActivity
import com.teo.parent.nav.ParentNavHost
import com.teo.parent.notifications.EventNotifications
import com.teo.parent.ui.theme.ParentalControlTheme
import dagger.hilt.android.AndroidEntryPoint

@AndroidEntryPoint
// FragmentActivity (still a ComponentActivity) because BiometricPrompt needs one — see BiometricUnlock.
class MainActivity : FragmentActivity() {
    // MainActivity is singleTask (manifest) so tapping a notification while the app is already
    // running delivers here via onNewIntent instead of spawning a second instance — this state is
    // what actually carries the deep-link across that.
    private val openInstallApprovals = mutableStateOf(false)
    private val openLaptopFamily = mutableStateOf<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        openInstallApprovals.value = consumeDeepLink(intent)
        openLaptopFamily.value = intent?.getStringExtra(EventNotifications.EXTRA_OPEN_LAPTOP_FAMILY)
        setContent {
            ParentalControlTheme {
                Surface(modifier = Modifier.fillMaxSize()) {
                    ParentNavHost(openInstallApprovals = openInstallApprovals, openLaptopFamily = openLaptopFamily)
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        openInstallApprovals.value = consumeDeepLink(intent)
        intent.getStringExtra(EventNotifications.EXTRA_OPEN_LAPTOP_FAMILY)?.let { openLaptopFamily.value = it }
    }

    private fun consumeDeepLink(intent: Intent?): Boolean =
        intent?.getBooleanExtra(EventNotifications.EXTRA_OPEN_INSTALL_APPROVALS, false) == true
}
