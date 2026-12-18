package com.tuvima.library.mobile

import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.SwipeToDismissBox
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.material3.SwipeToDismissBoxDefaults
import androidx.compose.material3.SwipeToDismissBoxState
import androidx.compose.material3.SwipeToDismissBoxValue
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import java.text.DateFormat
import java.util.Date

private val target = Modifier.heightIn(min = TuvimaTokens.touchArea)

@Composable
internal fun BackupCounts(progress: BackupProgress, skips: BackupSkips) {
    val report = progress.report(skips)
    Text("${report.verified} of ${progress.total} verified · ${report.pending} pending")
    if (report.failed + report.skipped > 0) {
        Text("${report.failed} need attention · ${report.skipped} skipped", style = MaterialTheme.typography.bodyMedium)
    }
}

// Keep the controls outside the scrolling list, even for a roll with hundreds of incomplete files.
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun BackupQueueSheet(
    queue: CameraBackup,
    policy: BackupPolicy,
    progress: BackupProgress,
    skips: BackupSkips,
    close: () -> Unit,
) {
    var showHistory by remember { mutableStateOf(false) }
    val history by queue.history.collectAsState()
    val active = remember(progress.issues, skips) { progress.issues.filterNot { it.file.identity in skips.ids } }
    val skipped = progress.issues.size - active.size
    val available = !policy.paused && policy.waiting(LocalContext.current) == null
    ModalBottomSheet(
        onDismissRequest = close,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = TuvimaTokens.pageMarginCompact, vertical = TuvimaTokens.space3),
            verticalArrangement = Arrangement.spacedBy(TuvimaTokens.space2),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(if (showHistory) "Backup history" else "Backup queue", Modifier.weight(1f),
                    style = MaterialTheme.typography.titleLarge)
                TextButton(onClick = close, modifier = target) { Text("Close") }
            }
            if (showHistory) {
                if (history.checks.isEmpty()) Text("No checks completed yet.")
                LazyColumn(Modifier.weight(1f, fill = false)) {
                    items(history.checks) { check ->
                        Column(Modifier.padding(vertical = TuvimaTokens.space2)) {
                            Text(DateFormat.getDateTimeInstance().format(Date(check.time)))
                            Text("${check.verified} verified · ${check.failed} incomplete · ${check.skipped} skipped",
                                style = MaterialTheme.typography.bodySmall)
                        }
                        HorizontalDivider()
                    }
                }
                TextButton(onClick = { showHistory = false }, modifier = target.fillMaxWidth()) { Text("Back to queue") }
                return@Column
            }
            BackupCounts(progress, skips)
            if (active.isEmpty()) {
                Text(if (progress.total > progress.done + skipped) "Waiting for backup to finish." else "No files waiting for retry.")
            } else {
                Text("Swipe left to skip a file until you restore it.", style = MaterialTheme.typography.bodySmall)
                LazyColumn(Modifier.fillMaxWidth().weight(1f, fill = false)) {
                    items(active, key = { it.file.identity }) { issue ->
                        BackupQueueRow(issue) { queue.skip(policy, issue.file) }
                        HorizontalDivider()
                    }
                }
            }
            if (skipped > 0) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("$skipped skipped", Modifier.weight(1f))
                    TextButton(onClick = { queue.restore(policy, all = false) }, modifier = target) { Text("Undo") }
                    if (skipped > 1) {
                        TextButton(onClick = { queue.restore(policy, all = true) }, modifier = target) { Text("Restore all") }
                    }
                }
            }
            if (active.isNotEmpty()) {
                if (!available) Text(policy.waiting(LocalContext.current).orEmpty(), style = MaterialTheme.typography.bodySmall)
                Button(
                    onClick = { queue.checkNow(policy); close() },
                    enabled = available && progress.state != "running",
                    modifier = target.fillMaxWidth(),
                ) { Text("Retry all (${active.size})") }
            }
            TextButton(onClick = { showHistory = true }, modifier = target.fillMaxWidth()) { Text("View history") }
        }
    }
}

@Composable
private fun BackupQueueRow(issue: BackupIssue, skip: () -> Unit) {
    // A saved dismissal must never immediately skip a row restored by Undo.
    val threshold = SwipeToDismissBoxDefaults.positionalThreshold
    SwipeToDismissBox(
        state = remember { SwipeToDismissBoxState(SwipeToDismissBoxValue.Settled, threshold) },
        enableDismissFromStartToEnd = false,
        onDismiss = { skip() },
        backgroundContent = {
            Box(
                Modifier.fillMaxSize().background(MaterialTheme.colorScheme.primary).padding(TuvimaTokens.space3),
                contentAlignment = Alignment.CenterEnd,
            ) { Text("Skip", color = MaterialTheme.colorScheme.onPrimary) }
        },
    ) {
        Column(
            target.fillMaxWidth().background(MaterialTheme.colorScheme.surface)
                .semantics(mergeDescendants = true) {
                    customActions = listOf(CustomAccessibilityAction("Skip this file") { skip(); true })
                }
                .onKeyEvent {
                    if (it.type == KeyEventType.KeyUp && it.key == Key.Delete) {
                        skip()
                        true
                    } else false
                }
                .focusable().padding(TuvimaTokens.space3),
        ) {
            Text(issue.file.name, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleSmall)
            Text(issue.reason, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}
