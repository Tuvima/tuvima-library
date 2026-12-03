package com.tuvima.library.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.tuvima.library.core.FilmDownloadSheet
import com.tuvima.library.core.FilmVersionWords

/**
 * The film page's Download sheet (spec mobile-versions-of-films section 6): where the film's mobile copy stands in the Dashboard's own
 * words ("Ready to download · 0.7 GB", "Queued for tonight"), what the copy holds, and a Download button. There is no quality choice.
 * Only when a film has more than one version (Mobile and High) are they listed, each with its size, and one is chosen. [onDownload]
 * gets the profile key to ask the Engine for; the page does the queueing and says in words what began.
 */
@Composable
internal fun FilmDownloadSheetDialog(
    sheet: FilmDownloadSheet,
    loading: Boolean,
    note: String?,
    canDownload: Boolean,
    onDownload: (String) -> Unit,
    onDismiss: () -> Unit,
) {
    var chosen by remember(sheet.versions) { mutableStateOf(sheet.versions.firstOrNull()?.label) }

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
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = TuvimaTokens.controlHeight).clickable { chosen = row.label },
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RadioButton(selected = chosen == row.label, onClick = { chosen = row.label })
                        Text("${row.name} · ${row.detail}")
                    }
                }
                Text(
                    "Copies use your storage limit. They expire after a while and can be downloaded again.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        },
        confirmButton = {
            Button(
                onClick = { onDownload(FilmVersionWords.profileKeyFor(chosen)) },
                enabled = canDownload,
                modifier = Modifier.heightIn(min = TuvimaTokens.controlHeight),
            ) { Text("Download") }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, modifier = Modifier.heightIn(min = TuvimaTokens.controlHeight)) { Text("Cancel") }
        },
    )
}
