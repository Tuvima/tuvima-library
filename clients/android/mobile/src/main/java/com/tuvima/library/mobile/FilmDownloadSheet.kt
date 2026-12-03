package com.tuvima.library.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.tuvima.library.core.FilmDownloadSheet

/**
 * The film page's Download sheet (spec mobile-versions-of-films section 6): where the film's mobile copy stands in the Dashboard's own
 * words ("Ready to download · 0.7 GB", "Waiting for tonight"), what the copy holds, and a Download button. There is no quality choice:
 * a device always downloads the Mobile copy. Only when a film has more than one version are they listed, each with its size; High is
 * information only ("also on your computer, only plays on your home network"). [onDownload] is called when Download is tapped; the page
 * does the queueing with the Mobile profile and says in words what began.
 */
@Composable
internal fun FilmDownloadSheetDialog(
    sheet: FilmDownloadSheet,
    loading: Boolean,
    note: String?,
    canDownload: Boolean,
    onDownload: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Download") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (loading) {
                    Text("Checking this film's copy…", style = MaterialTheme.typography.bodyMedium)
                } else {
                    if (sheet.stateText.isNotBlank()) Text(sheet.stateText, style = MaterialTheme.typography.bodyLarge)
                    sheet.holdsText?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
                }
                note?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
                sheet.versions.forEach { row ->
                    Text("${row.name} · ${row.detail}", style = MaterialTheme.typography.bodyMedium)
                }
                Text(
                    "Copies use your storage limit and stay on your device until you remove them.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        },
        confirmButton = {
            Button(
                onClick = onDownload,
                enabled = canDownload,
                modifier = Modifier.heightIn(min = TuvimaTokens.controlHeight),
            ) { Text("Download") }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, modifier = Modifier.heightIn(min = TuvimaTokens.controlHeight)) { Text("Cancel") }
        },
    )
}
