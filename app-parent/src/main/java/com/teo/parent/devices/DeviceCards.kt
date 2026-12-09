package com.teo.parent.devices

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.teo.core.R as CoreR
import com.teo.core.model.Device
import com.teo.core.ui.components.IconTile
import com.teo.core.ui.components.NestCard
import com.teo.core.ui.components.StatusText
import com.teo.core.ui.theme.NestColors
import com.teo.core.util.OfflineCode
import kotlinx.coroutines.delay

/** Quick choices for how long the laptop opens; any other duration via "Другое время". */
private val QUICK_GRANT_MINUTES = listOf(15, 30, 60, 120)

/** Home-screen card for a laptop: its gate status at a glance, and — when the child is asking
 *  to sign in — the answer buttons right on the card. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DeviceCard(
    device: Device,
    onClick: () -> Unit,
    onGrant: (Int) -> Unit = {},
    onDeny: () -> Unit = {}
) {
    NestCard(modifier = Modifier.fillMaxWidth(), onClick = onClick) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            IconTile(
                CoreR.drawable.nest_ic_laptop,
                tint = if (device.hasPendingLoginRequest) NestColors.Danger else NestColors.Navy,
                background = if (device.hasPendingLoginRequest) NestColors.DangerTint else NestColors.NavyTint
            )
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(device.label.ifBlank { "Ноутбук" }, style = MaterialTheme.typography.titleMedium)
                DeviceStatusLine(device)
            }
        }
        if (device.hasPendingLoginRequest) {
            Spacer(Modifier.height(14.dp))
            Text("Разрешить на:", style = MaterialTheme.typography.labelMedium, color = NestColors.InkSecondary)
            Spacer(Modifier.height(8.dp))
            // Answering from the home screen is one tap: a tile opens the laptop right away.
            DurationTiles(selected = null, onPick = onGrant)
            Spacer(Modifier.height(4.dp))
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClick, modifier = Modifier.weight(1f)) { Text("Другое время") }
                TextButton(
                    onClick = onDeny,
                    colors = ButtonDefaults.textButtonColors(contentColor = NestColors.Danger),
                    modifier = Modifier.weight(1f)
                ) { Text("Отклонить") }
            }
        }
    }
}

@Composable
private fun DeviceStatusLine(device: Device) {
    val left = device.grantMinutesLeft
    when {
        !device.loginGate -> Text(
            if (device.dailyLimitMinutes != null) "Сегодня ${device.todayMinutesUsed} из ${device.dailyLimitMinutes} мин"
            else "Вход без разрешения · сегодня ${device.todayMinutesUsed} мин",
            style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
        )
        device.hasPendingLoginRequest -> StatusText("Просит войти", NestColors.Danger, icon = CoreR.drawable.nest_ic_bell)
        grantOnItsWay(device) -> StatusText(
            "Разрешено на ${formatMinutes(device.loginGrant!!.minutes)} · ноутбук открывается…",
            NestColors.Success, icon = CoreR.drawable.nest_ic_lock_open
        )
        left != null && left > 0 && !device.gateShowing ->
            StatusText("Открыт · осталось ${formatMinutes(left)}", NestColors.Success, icon = CoreR.drawable.nest_ic_lock_open)
        else -> StatusText("Закрыт · ждёт разрешения", NestColors.InkSecondary, icon = CoreR.drawable.nest_ic_lock)
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun DeviceDetailSheet(
    device: Device,
    onDismiss: () -> Unit,
    onSetLimit: (Int?) -> Unit,
    onLockNow: () -> Unit,
    onRemove: () -> Unit,
    onGrant: (Int) -> Unit = {},
    onDeny: () -> Unit = {},
    onSetLoginGate: (Boolean) -> Unit = {},
    loadOfflineSecret: suspend () -> ByteArray? = { null }
) {
    var limitMinutes by remember { mutableIntStateOf(device.dailyLimitMinutes ?: 60) }
    var limitEnabled by remember { mutableStateOf(device.dailyLimitMinutes != null) }
    var showRemoveConfirm by remember { mutableStateOf(false) }
    var showOfflineCode by remember { mutableStateOf(false) }
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)

    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = sheetState, containerColor = NestColors.Background) {
        Column(
            modifier = Modifier
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp)
                .padding(bottom = 32.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconTile(CoreR.drawable.nest_ic_laptop)
                Spacer(Modifier.width(12.dp))
                Column {
                    Text(device.label.ifBlank { "Ноутбук" }, style = MaterialTheme.typography.titleLarge)
                    DeviceStatusLine(device)
                }
            }

            if (device.loginGate) {
                LaptopGrantCard(device = device, onGrant = onGrant, onDeny = onDeny, onLockNow = onLockNow)

                NestCard(modifier = Modifier.fillMaxWidth(), onClick = { showOfflineCode = true }) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        IconTile(CoreR.drawable.nest_ic_key_round)
                        Spacer(Modifier.width(12.dp))
                        Column(Modifier.weight(1f)) {
                            Text("Код без интернета", style = MaterialTheme.typography.titleMedium)
                            Text(
                                "Если на ноутбуке нет интернета: продиктуйте код, он откроет ноутбук на выбранное время",
                                style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
                            )
                        }
                    }
                }
            }

            NestCard(modifier = Modifier.fillMaxWidth()) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("Вход только с разрешения", style = MaterialTheme.typography.titleMedium)
                        Text(
                            "После входа в Windows ноутбук закрыт, пока вы не разрешите",
                            style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
                        )
                    }
                    Spacer(Modifier.width(12.dp))
                    Switch(checked = device.loginGate, onCheckedChange = onSetLoginGate)
                }
            }

            NestCard(modifier = Modifier.fillMaxWidth()) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("Дневной лимит", style = MaterialTheme.typography.titleMedium)
                        Text(
                            "Сегодня использовано ${device.todayMinutesUsed} мин",
                            style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
                        )
                    }
                    Switch(checked = limitEnabled, onCheckedChange = {
                        limitEnabled = it
                        if (!it) onSetLimit(null)
                    })
                }
                if (limitEnabled) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
                        horizontalArrangement = Arrangement.Center,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        IconButton(onClick = { limitMinutes = (limitMinutes - 5).coerceAtLeast(5) }) {
                            Text("–", style = MaterialTheme.typography.headlineMedium)
                        }
                        Text("$limitMinutes мин/день", style = MaterialTheme.typography.titleLarge, modifier = Modifier.width(150.dp), textAlign = TextAlign.Center)
                        IconButton(onClick = { limitMinutes = (limitMinutes + 5).coerceAtMost(720) }) {
                            Text("+", style = MaterialTheme.typography.headlineMedium)
                        }
                    }
                    Button(onClick = { onSetLimit(limitMinutes) }, modifier = Modifier.fillMaxWidth()) { Text("Сохранить лимит") }
                }
            }

            if (!device.loginGate) {
                OutlinedButton(onClick = onLockNow, modifier = Modifier.fillMaxWidth()) { Text("Заблокировать сейчас") }
            }

            TextButton(
                onClick = { showRemoveConfirm = true },
                modifier = Modifier.fillMaxWidth(),
                colors = ButtonDefaults.textButtonColors(contentColor = NestColors.Danger)
            ) { Text("Отвязать устройство") }
        }
    }

    if (showOfflineCode) {
        OfflineCodeDialog(loadSecret = loadOfflineSecret, onDismiss = { showOfflineCode = false })
    }

    if (showRemoveConfirm) {
        AlertDialog(
            onDismissRequest = { showRemoveConfirm = false },
            title = { Text("Отвязать устройство?") },
            text = { Text("Ноутбук перестанет получать лимиты и команды от этого аккаунта.") },
            confirmButton = {
                TextButton(onClick = {
                    showRemoveConfirm = false
                    onRemove()
                }) { Text("Отвязать") }
            },
            dismissButton = {
                TextButton(onClick = { showRemoveConfirm = false }) { Text("Отмена") }
            }
        )
    }
}

/** "Открыть ноутбук" in the laptop's sheet: pick a duration (a tile or the stepper), then one
 *  clear action button — no keyboard, no half-row of buttons, and a tap on a tile can't open the
 *  laptop by mistake. */
@Composable
fun LaptopGrantCard(device: Device, onGrant: (Int) -> Unit, onDeny: () -> Unit, onLockNow: () -> Unit) {
    var grantMinutes by remember { mutableIntStateOf(30) }
    val running = device.grantMinutesLeft?.let { it > 0 && !device.gateShowing } == true
    NestCard(modifier = Modifier.fillMaxWidth()) {
        Text(
            if (running) "Изменить время" else if (device.hasPendingLoginRequest) "Сын просит войти" else "Открыть ноутбук",
            style = MaterialTheme.typography.titleMedium
        )
        Text(
            "Время считается, только пока ноутбук открыт и не спит.",
            style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
        )
        Spacer(Modifier.height(14.dp))
        DurationTiles(selected = grantMinutes, onPick = { grantMinutes = it })
        Spacer(Modifier.height(10.dp))
        MinutesStepper(minutes = grantMinutes, onChange = { grantMinutes = it })
        Spacer(Modifier.height(14.dp))
        Button(
            onClick = { onGrant(grantMinutes) },
            modifier = Modifier.fillMaxWidth().height(52.dp),
            shape = RoundedCornerShape(14.dp)
        ) {
            Text("Открыть на ${formatMinutes(grantMinutes)}", style = MaterialTheme.typography.titleSmall)
        }
        if (device.hasPendingLoginRequest) {
            TextButton(
                onClick = onDeny,
                colors = ButtonDefaults.textButtonColors(contentColor = NestColors.Danger),
                modifier = Modifier.fillMaxWidth()
            ) { Text("Отклонить запрос") }
        }
        if (running) {
            Spacer(Modifier.height(8.dp))
            OutlinedButton(
                onClick = onLockNow,
                modifier = Modifier.fillMaxWidth().height(48.dp),
                shape = RoundedCornerShape(14.dp)
            ) { Text("Закрыть ноутбук сейчас") }
        }
    }
}

/** The quick durations as four equal tiles in one row — they never wrap, so "2 ч" can't end up on
 *  a line of its own. [selected] is highlighted (null = none, for the home card's one-tap tiles). */
@Composable
private fun DurationTiles(selected: Int?, onPick: (Int) -> Unit) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        QUICK_GRANT_MINUTES.forEach { minutes ->
            val isSelected = minutes == selected
            Surface(
                onClick = { onPick(minutes) },
                shape = RoundedCornerShape(14.dp),
                color = if (isSelected) NestColors.Navy else NestColors.NavyTint,
                contentColor = if (isSelected) Color.White else NestColors.Navy,
                modifier = Modifier.weight(1f).height(52.dp)
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Text(formatMinutes(minutes), style = MaterialTheme.typography.titleSmall, maxLines = 1)
                }
            }
        }
    }
}

private const val MIN_GRANT = 5
private const val MAX_GRANT = 720

/** "−  45 мин  +" for any other duration: steps of 5 min up to an hour, 15 min above. */
@Composable
private fun MinutesStepper(minutes: Int, onChange: (Int) -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(14.dp))
            .background(NestColors.Background)
            .padding(6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        StepButton("−", enabled = minutes > MIN_GRANT) {
            onChange((if (minutes > 60) minutes - 15 else minutes - 5).coerceAtLeast(MIN_GRANT))
        }
        Text(
            formatMinutes(minutes),
            style = MaterialTheme.typography.titleLarge,
            color = NestColors.Ink,
            textAlign = TextAlign.Center,
            modifier = Modifier.weight(1f)
        )
        StepButton("+", enabled = minutes < MAX_GRANT) {
            onChange((if (minutes >= 60) minutes + 15 else minutes + 5).coerceAtMost(MAX_GRANT))
        }
    }
}

@Composable
private fun StepButton(symbol: String, enabled: Boolean, onClick: () -> Unit) {
    Surface(
        onClick = onClick,
        enabled = enabled,
        shape = CircleShape,
        color = NestColors.Surface,
        contentColor = if (enabled) NestColors.Navy else NestColors.Silver,
        shadowElevation = 1.dp,
        modifier = Modifier.size(44.dp)
    ) {
        Box(contentAlignment = Alignment.Center) {
            Text(symbol, fontSize = 22.sp, style = MaterialTheme.typography.titleLarge)
        }
    }
}

/** A parent just granted time and the laptop hasn't picked it up yet (it checks every few
 *  seconds) — without this the card kept saying "Закрыт" right after pressing "15 мин". */
private fun grantOnItsWay(device: Device): Boolean {
    val grant = device.loginGrant ?: return false
    if (grant.minutes <= 0 || grant.grantId.isEmpty() || grant.grantId == device.activeGrantId) return false
    val grantedAt = grant.grantedAt?.time ?: return true // server timestamp not back yet — just written
    return System.currentTimeMillis() - grantedAt < 3 * 60_000
}

/** Shows the rolling offline code for the chosen duration — see core OfflineCode. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun OfflineCodeDialog(loadSecret: suspend () -> ByteArray?, onDismiss: () -> Unit) {
    var secret by remember { mutableStateOf<ByteArray?>(null) }
    var loaded by remember { mutableStateOf(false) }
    var minutes by remember { mutableIntStateOf(60) }
    var now by remember { mutableLongStateOf(System.currentTimeMillis() / 1000) }

    LaunchedEffect(Unit) {
        secret = runCatching { loadSecret() }.getOrNull()
        loaded = true
    }
    LaunchedEffect(Unit) {
        while (true) {
            now = System.currentTimeMillis() / 1000
            delay(1000)
        }
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Код без интернета") },
        text = {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    "Выберите время и продиктуйте код. Сын вводит его на ноутбуке в поле «Код от мамы».",
                    style = MaterialTheme.typography.bodyMedium
                )
                Spacer(Modifier.height(12.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    OfflineCode.MINUTE_OPTIONS.forEach { option ->
                        FilterChip(selected = option == minutes, onClick = { minutes = option }, label = { Text(formatMinutes(option)) })
                    }
                }
                Spacer(Modifier.height(16.dp))
                val s = secret
                when {
                    !loaded -> CircularProgressIndicator()
                    s == null -> Text(
                        "Ноутбук ещё не прислал ключ для кодов. Запустите на нём установку Nest Kid заново.",
                        color = NestColors.Danger, style = MaterialTheme.typography.bodyMedium
                    )
                    else -> {
                        val code = OfflineCode.generate(s, minutes, now)
                        Text(code.take(3) + " " + code.drop(3), fontSize = 40.sp, style = MaterialTheme.typography.displaySmall, color = NestColors.Navy)
                        Text(
                            "Обновится через ${OfflineCode.secondsLeft(now)} с · действует около 2 минут",
                            style = MaterialTheme.typography.bodySmall, color = NestColors.InkSecondary
                        )
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text("Готово") } }
    )
}

fun formatMinutes(minutes: Int): String = when {
    minutes < 60 -> "$minutes мин"
    minutes % 60 == 0 -> "${minutes / 60} ч"
    else -> "${minutes / 60} ч ${minutes % 60} мин"
}
