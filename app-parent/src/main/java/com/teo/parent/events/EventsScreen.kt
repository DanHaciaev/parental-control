package com.teo.parent.events

import androidx.annotation.DrawableRes
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import com.teo.core.ui.components.NestStyledCard as Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.hilt.navigation.compose.hiltViewModel
import com.teo.core.R as CoreR
import com.teo.core.model.EventLogEntry
import com.teo.core.model.EventType
import com.teo.parent.R
import com.teo.parent.dashboard.EmojiIcon

@Composable
fun EventsScreen(viewModel: EventsViewModel = hiltViewModel()) {
    val uiState by viewModel.uiState.collectAsState()

    Box(modifier = Modifier.fillMaxSize()) {
        when {
            uiState.loading -> CircularProgressIndicator(modifier = Modifier.align(Alignment.Center))
            uiState.events.isEmpty() -> Text(
                text = "Пока нет уведомлений",
                modifier = Modifier.align(Alignment.Center).padding(32.dp)
            )
            else -> LazyColumn(
                contentPadding = PaddingValues(16.dp),
                verticalArrangement = androidx.compose.foundation.layout.Arrangement.spacedBy(8.dp)
            ) {
                items(uiState.events, key = { it.id }) { event ->
                    EventCard(event = event, onSeen = { viewModel.markRead(event) })
                }
            }
        }
    }
}

@Composable
private fun EventCard(event: EventLogEntry, onSeen: () -> Unit) {
    LaunchedEffect(event.id) { onSeen() }
    Card(
        shape = RoundedCornerShape(16.dp),
        colors = CardDefaults.cardColors(
            containerColor = if (event.read) MaterialTheme.colorScheme.surface
            else MaterialTheme.colorScheme.surfaceVariant
        ),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(modifier = Modifier.padding(16.dp)) {
            EmojiIcon(eventIconRes(event.type), size = 28.dp)
            Column(modifier = Modifier.padding(start = 12.dp)) {
                Text(text = event.message, style = MaterialTheme.typography.titleMedium)
            }
        }
    }
}

@DrawableRes
private fun eventIconRes(type: EventType): Int = when (type) {
    EventType.NEW_INSTALL -> CoreR.drawable.nest_ic_package
    EventType.LIMIT_REACHED -> CoreR.drawable.nest_ic_alarm_clock
    EventType.UNINSTALL_ATTEMPT_BLOCKED -> CoreR.drawable.nest_ic_shield
    EventType.LOW_BATTERY -> CoreR.drawable.nest_ic_battery_medium
    EventType.SOS -> CoreR.drawable.nest_ic_siren
    EventType.GEOFENCE -> CoreR.drawable.nest_ic_map_pin
    EventType.PROTECTION_TAMPERED -> CoreR.drawable.nest_ic_triangle_alert
    EventType.LAPTOP_LOGIN_REQUEST -> CoreR.drawable.nest_ic_laptop
    EventType.LAPTOP_GATE_TAMPERED -> CoreR.drawable.nest_ic_triangle_alert
    EventType.LOCATION_DISABLED -> CoreR.drawable.nest_ic_ban
    EventType.INSTALL_ATTEMPT -> CoreR.drawable.nest_ic_package
    EventType.AIRPLANE_MODE_ENABLED -> CoreR.drawable.nest_ic_triangle_alert
}
