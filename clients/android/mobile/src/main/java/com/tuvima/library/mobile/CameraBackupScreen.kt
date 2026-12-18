package com.tuvima.library.mobile

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.FilterChip
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import com.tuvima.library.core.BackupAssignment
import com.tuvima.library.core.BackupProfile
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import java.text.DateFormat
import java.util.Date
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val control = Modifier.heightIn(min = TuvimaTokens.touchArea)

private fun backupError(error: Exception) = when ((error as? TuvimaHttpException)?.statusCode) {
    401 -> "Sign in again to set up backup."
    403, 428 -> "Check the profile PIN and your permission to upload to this person."
    409 -> "Refresh the destination. Check that mobile backup is enabled and View storage is writable."
    429 -> "Too many attempts. Wait a few minutes and try again."
    507 -> "Library storage is full."
    else -> "Cannot check backup. Check your connection, View access and managed storage in Library."
}

@Composable
internal fun CameraBackupScreen(app: TuvimaMobileApplication, client: TuvimaClient, back: () -> Unit) {
    val queue = app.cameraBackup
    val policy by queue.policy.collectAsState()
    val saved = policy?.takeIf { it.current(client) }
    var state by remember { mutableStateOf<Load<BackupAssignment>>(Load.Loading) }
    var refresh by remember { mutableIntStateOf(0) }
    var edit by remember { mutableStateOf(false) }

    Column(Modifier.fillMaxSize().padding(horizontal = TuvimaTokens.pageMarginCompact)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = back, modifier = control) { Text("Back") }
            Text("Photo backup", Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
            TextButton(onClick = { refresh++ }, modifier = control) { Text("Refresh") }
        }
        if (client.backupDeviceId() == null) {
            Text("To allow backup, sign out and pair again with photos and photo backup enabled.")
            return@Column
        }
        LaunchedEffect(refresh) {
            state = Load.Loading
            state = try {
                val assignment = client.backupAssignment()
                check(assignment.deviceId == client.backupDeviceId())
                if (saved != null && !saved.paused && !saved.authorized(assignment)) queue.pause(saved)
                Load.Ready(assignment)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                Load.Failed(backupError(error))
            }
        }
        if (saved != null && !saved.paused && state is Load.Failed) {
            OutlinedButton(onClick = { queue.pause(saved) }, modifier = control) { Text("Pause backup") }
        }
        LoadView(state, { refresh++ }) { assignment ->
            val active = saved?.takeIf { it.authorized(assignment) }
            val owner = assignment.choice()
            val scroll = key(edit, active?.partition) { rememberScrollState() }
            Column(
                Modifier.verticalScroll(scroll).padding(vertical = TuvimaTokens.space3),
                verticalArrangement = Arrangement.spacedBy(TuvimaTokens.space3),
            ) {
                if (active != null && owner != null && !edit) {
                    BackupStatus(queue, active, owner, client.currentProfileId() == active.owner) {
                        queue.pause(active)
                        edit = true
                    }
                } else if (assignment.profiles.isEmpty()) {
                    Text("Backup is off. Ask your administrator to check profile access, View and the managed folder.")
                } else {
                    val previous = assignment.profiles.find { it.profileId == saved?.owner }
                    if (saved != null && active == null) {
                        Text("Backup paused. The destination changed. Previous copies stay with ${previous?.displayName ?: "the previous owner"}.")
                    }
                    val ownSettings = active?.takeIf { it.owner == client.currentProfileId() }
                    BackupSetup(app, client, assignment, ownSettings, saved != null) {
                        edit = false
                        refresh++
                    }
                }
                Text(
                    "Android schedules checks when conditions allow. Originals stay on this phone. Backup never shares them or frees space.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }
    }
}

@Composable
private fun BackupStatus(queue: CameraBackup, saved: BackupPolicy, owner: BackupProfile, showDetails: Boolean, edit: () -> Unit) {
    val progress by queue.progress.collectAsState()
    val last by queue.lastCheck.collectAsState()
    val lastVerified by queue.lastVerified.collectAsState()
    val skips by queue.skips.collectAsState()
    var showQueue by remember(saved.partition) { mutableStateOf(false) }
    val context = LocalContext.current
    Text("${owner.displayName} · Private", style = MaterialTheme.typography.titleLarge)
    Text(saved.waiting(context) ?: progress.message)
    if (!showDetails) {
        Text("Switch to ${owner.displayName} to see private folders and progress.")
        if (!saved.paused) {
            OutlinedButton(onClick = { queue.pause(saved) }, modifier = control) { Text("Pause backup") }
        }
        OutlinedButton(onClick = edit, modifier = control) { Text("Pause and choose a destination") }
        return
    }
    if (progress.total > 0) {
        LinearProgressIndicator(
            progress = { (progress.done + progress.fraction) / progress.total },
            modifier = Modifier.fillMaxWidth(),
        )
        BackupCounts(progress, skips)
    }
    if (lastVerified > 0) Text("Last verified ${DateFormat.getDateTimeInstance().format(Date(lastVerified))}")
    if (last > 0) Text("Last successful check ${DateFormat.getDateTimeInstance().format(Date(last))}")
    Text(
        listOf(
            if (saved.access == RollAccess.Limited) "Selected files only" else "Full photo access",
            if (saved.selection.videos) "Photos and videos" else "Photos",
            if (saved.wifi) "Wi-Fi only" else "Mobile data allowed",
            if (saved.charging) "While charging" else "On battery or power",
        ).joinToString(" · "),
        style = MaterialTheme.typography.bodyMedium,
    )
    if (saved.selection.since > 0) {
        Text("New only · ${DateFormat.getDateTimeInstance().format(Date(saved.selection.since * 1000))}")
    }
    Text(saved.selection.folders.joinToString("\n"))
    Row(horizontalArrangement = Arrangement.spacedBy(TuvimaTokens.space2)) {
        if (saved.paused) {
            Button(
                onClick = { queue.save(saved.copy(paused = false, token = UUID.randomUUID().toString())) },
                enabled = context.rollAccess(saved.selection.videos) == saved.access,
                modifier = control,
            ) { Text("Resume") }
        } else {
            OutlinedButton(onClick = { queue.pause(saved) }, modifier = control) { Text("Pause") }
            if (progress.issues.isEmpty()) {
                Button(onClick = { queue.checkNow(saved) }, modifier = control) { Text("Back up now") }
            }
        }
    }
    OutlinedButton(onClick = { showQueue = true }, modifier = control.fillMaxWidth()) {
        Text(if (progress.issues.isEmpty()) "Backup queue" else "Review queue")
    }
    OutlinedButton(onClick = edit, modifier = control) { Text("Pause and change settings") }
    if (showQueue) BackupQueueSheet(queue, saved, progress, skips) { showQueue = false }
}

@Composable
private fun BackupSetup(
    app: TuvimaMobileApplication,
    client: TuvimaClient,
    assignment: BackupAssignment,
    active: BackupPolicy?,
    hadBackup: Boolean,
    saved: () -> Unit,
) {
    val scope = rememberCoroutineScope()
    var target by remember { mutableStateOf(assignment.choice()) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    Text("Private destination", style = MaterialTheme.typography.titleMedium)
    Text("Browsing as someone else won’t change who receives this phone’s originals.")
    if (assignment.defaultProfileId == null || assignment.profiles.size > 1) {
        assignment.profiles.forEach { person ->
            FilterChip(
                selected = target == person, onClick = { target = person },
                label = { Text(person.displayName) }, modifier = control, enabled = !busy,
            )
        }
    }
    val person = target ?: return
    val prior = active?.takeIf { it.owner == person.profileId }
    key(person.profileId) {
        var pin by remember { mutableStateOf("") }
        Text("Back up to ${person.displayName}", style = MaterialTheme.typography.titleMedium)
        val needsPin = person.requiresPin && prior == null
        if (needsPin) ProfilePinField(person.displayName, pin) { pin = it }
        if (active != null && prior == null) {
            Text("Earlier copies stay with ${assignment.choice()?.displayName}. Choose Existing and new only to copy earlier originals again.")
        }
        val changed = prior == null && (hadBackup || assignment.revision > 0 || assignment.profileId != null)
        BackupSources(app, prior, changed, !busy && (!needsPin || pin.isNotBlank())) { selection, wifi, charging, access ->
            busy = true
            error = null
            scope.launch {
                try {
                    // A local preference edit must not rotate the assignment or abandon resumable work.
                    val confirmed = if (prior == null) {
                        client.confirmBackup(person.profileId, assignment.revision, pin.ifBlank { null })
                    } else {
                        client.backupAssignment().also { check(prior.authorized(it)) }
                    }
                    check(confirmed.permits(assignment.deviceId, person.profileId, confirmed.revision))
                    check(confirmed.deviceId == client.backupDeviceId() && client === app.client)
                    check(access == app.rollAccess(selection.videos))
                    app.cameraBackup.save(
                        BackupPolicy(client.serverOrigin, confirmed.deviceId, person.profileId, confirmed.revision,
                            selection, wifi, charging, access),
                    )
                    saved()
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (failure: Exception) {
                    error = backupError(failure)
                } finally {
                    pin = ""
                    busy = false
                }
            }
        }
        error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
    }
}

@Composable
private fun BackupSources(
    app: TuvimaMobileApplication,
    prior: BackupPolicy?,
    changed: Boolean,
    enabled: Boolean,
    accept: (CameraSelection, Boolean, Boolean, RollAccess) -> Unit,
) {
    var videos by remember { mutableStateOf(prior?.selection?.videos ?: true) }
    var wifi by remember { mutableStateOf(prior?.wifi ?: true) }
    var charging by remember { mutableStateOf(prior?.charging ?: false) }
    var since by remember { mutableStateOf(prior?.selection?.since ?: if (changed) System.currentTimeMillis() / 1000 else 0L) }
    var folders by remember { mutableStateOf(prior?.selection?.folders) }
    var roll by remember { mutableStateOf<List<CameraFile>?>(null) }
    var scan by remember { mutableIntStateOf(0) }
    var failed by remember { mutableStateOf(false) }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { scan++ }
    val settings = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { scan++ }
    val access = app.rollAccess(videos)
    if (Build.VERSION.SDK_INT >= 33 &&
        app.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
    ) {
        TextButton(onClick = { permission.launch(arrayOf(Manifest.permission.POST_NOTIFICATIONS)) }, modifier = control) {
            Text("Allow backup notifications")
        }
    }
    ToggleOption("Include videos", videos) { videos = it }
    ToggleOption("Unmetered Wi-Fi only", wifi) { wifi = it }
    ToggleOption("Only while charging", charging) { charging = it }
    Text("Original quality includes location metadata. Android needs access to original locations to keep files intact.")
    if (access != RollAccess.Full) {
        if (access == RollAccess.Limited) Text("Only files you select are available. New camera photos may require another selection.")
        OutlinedButton(onClick = { permission.launch(photoPermissions(videos)) }, modifier = control) {
            Text(if (access == RollAccess.None) "Allow photo access" else "Choose more photos")
        }
        TextButton(onClick = {
            settings.launch(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${app.packageName}")))
        }, modifier = control) { Text("Android permission settings") }
    }
    LaunchedEffect(scan, videos, access) {
        roll = null
        failed = false
        if (access != RollAccess.None) {
            try {
                roll = withContext(Dispatchers.IO) { app.cameraRoll(videos) }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                failed = true
            }
        }
    }
    if (access == RollAccess.None) return
    if (failed) {
        TextButton(onClick = { scan++ }, modifier = control) { Text("Cannot read photos. Retry") }
        return
    }
    val files = roll
    if (files == null) {
        Text("Counting originals…")
        return
    }
    val choices = remember(files) { files.map { it.folder }.distinct().sorted() }
    val selected = folders ?: choices.filter { it.endsWith("/DCIM/Camera", ignoreCase = true) }
        .sortedByDescending { it.startsWith("external_primary/") }.take(1).toSet()
    Text("Folders", style = MaterialTheme.typography.titleMedium)
    if (choices.isEmpty()) Text("No accessible folders yet. Take a photo or review Android access.")
    (choices + selected).distinct().forEach { name ->
        ToggleOption(name, name in selected) { folders = if (it) selected + name else selected - name }
    }
    FilterChip(selected = since == 0L, onClick = { since = 0L }, modifier = control, label = { Text("Existing and new") })
    FilterChip(
        selected = since != 0L, modifier = control, label = { Text("New only") },
        onClick = { since = System.currentTimeMillis() / 1000 },
    )
    if (since != 0L) Text("New originals after ${DateFormat.getDateTimeInstance().format(Date(since * 1000))}")
    val selection = CameraSelection(selected, videos, since)
    val estimate = remember(files, selection) {
        val included = selection.files(files)
        val items = cameraItems(included).size
        "$items items · ${included.size} originals · up to ${OfflineLogic.formatBytes(included.sumOf { it.bytes })}"
    }
    Text(estimate)
    if (!wifi) Text("May use mobile data. Carrier charges may apply.", style = MaterialTheme.typography.bodySmall)
    Button(
        onClick = { accept(selection, wifi, charging, access) },
        modifier = control.fillMaxWidth(), enabled = enabled && selected.isNotEmpty(),
    ) { Text("Confirm and enable backup") }
}

@Composable
private fun ToggleOption(label: String, checked: Boolean, change: (Boolean) -> Unit) {
    Row(
        control.fillMaxWidth().toggleable(value = checked, role = Role.Checkbox, onValueChange = change),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(TuvimaTokens.space2),
    ) {
        Checkbox(checked, onCheckedChange = null)
        Text(label)
    }
}
