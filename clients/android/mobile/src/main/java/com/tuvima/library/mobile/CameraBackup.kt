package com.tuvima.library.mobile

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.os.BatteryManager
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.workDataOf
import com.tuvima.library.core.BackupAssignment
import com.tuvima.library.core.TransferStatus
import com.tuvima.library.core.TuvimaClient
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex

internal data class BackupPolicy(
    val server: String,
    val device: String,
    val owner: String,
    val revision: Long,
    val selection: CameraSelection,
    val wifi: Boolean,
    val charging: Boolean,
    val access: RollAccess,
    val paused: Boolean = false,
    val token: String = UUID.randomUUID().toString(),
) {
    val partition get() = "$server|$device|$owner|$revision"
    fun current(client: TuvimaClient) = server == client.serverOrigin && device == client.backupDeviceId()
    fun authorized(state: BackupAssignment) = state.permits(device, owner, revision)

    fun waiting(context: Context): String? = when (waitState(context)) {
        "paused" -> "Paused"
        "permission" -> "Photo access changed. Review your selection."
        "offline" -> "Waiting for network"
        "wifi" -> "Waiting for unmetered Wi-Fi"
        "power" -> "Waiting for power"
        else -> null
    }

    fun waitState(context: Context): String? {
        if (paused) return "paused"
        if (context.rollAccess(selection.videos) != access) return "permission"
        val network = context.getSystemService(ConnectivityManager::class.java)
        val active = network.getNetworkCapabilities(network.activeNetwork) ?: return "offline"
        if (wifi && (!active.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || network.isActiveNetworkMetered)) {
            return "wifi"
        }
        if (charging && !context.getSystemService(BatteryManager::class.java).isCharging) return "power"
        return null
    }
}

// Local receipts are an optimization. Only the server's idempotent begin response is
// authoritative for a partial transfer after an interrupted or lost acknowledgement.
internal class CameraManifest(context: Context) : SQLiteOpenHelper(context, "camera-backup.db", null, 1) {
    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """CREATE TABLE originals (
                binding TEXT NOT NULL, identity TEXT NOT NULL, sha TEXT NOT NULL, bytes INTEGER NOT NULL,
                session TEXT NOT NULL, acknowledged INTEGER NOT NULL, item TEXT,
                PRIMARY KEY(binding, identity))""",
        )
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    fun filed(policy: BackupPolicy): Map<String, String> = buildMap {
        readableDatabase.rawQuery(
            "SELECT identity, sha FROM originals WHERE binding=? AND item IS NOT NULL",
            arrayOf(policy.partition),
        ).use {
            while (it.moveToNext()) {
                val key = it.getString(0)
                val digest = it.getString(1)
                put(key, digest)
                // A detached resource has already been copied. Do not silently restore it
                // as a standalone video when its main photo disappears from the roll.
                if (COMPANION_SEPARATOR in key) put(key.substringBefore(COMPANION_SEPARATOR), digest)
            }
        }
    }

    fun record(policy: BackupPolicy, file: CameraFile, key: String, digest: String, status: TransferStatus) {
        val row = ContentValues().apply {
            put("binding", policy.partition)
            put("identity", key)
            put("sha", digest)
            put("bytes", file.bytes)
            put("session", status.id)
            put("acknowledged", status.offset)
            put("item", status.itemId)
        }
        check(writableDatabase.replaceOrThrow("originals", null, row) >= 0)
    }

    fun clear() = writableDatabase.delete("originals", null, null)
}

internal class CameraBackup(private val app: TuvimaMobileApplication) {
    private val prefs = app.getSharedPreferences("camera-backup", Context.MODE_PRIVATE)
    private val manager get() = WorkManager.getInstance(app)
    private val manifest = CameraManifest(app)
    val lock = Mutex()
    val policy = MutableStateFlow(prefs.getString("token", null)?.let {
        BackupPolicy(
            prefs.getString("server", null)!!, prefs.getString("device", null)!!,
            prefs.getString("owner", null)!!, prefs.getLong("revision", -1),
            CameraSelection(
                prefs.getStringSet("folders", null)!!.toSet(),
                prefs.getBoolean("videos", true), prefs.getLong("since", 0),
            ),
            prefs.getBoolean("wifi", true), prefs.getBoolean("charging", false),
            RollAccess.valueOf(prefs.getString("access", null)!!), prefs.getBoolean("paused", true), it,
        )
    })
    val lastCheck = MutableStateFlow(prefs.getLong("last", 0))
    val progress = MutableStateFlow(BackupProgress("Waiting for Android"))

    val history = MutableStateFlow(BackupHistory.decode(prefs.getString("checks", null)))
    val skips = MutableStateFlow(BackupSkips.decode(prefs.getString("skips", null)))
    val lastVerified = MutableStateFlow(prefs.getLong("verified", 0))
    private val reports = Channel<BackupPolicy>(Channel.CONFLATED)

    init {
        // A slow or unreachable progress endpoint must never delay the transfer worker.
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            for (expected in reports) {
                val client = app.client ?: continue
                if (!expected.current(client)) continue
                val report = synchronized(this@CameraBackup) {
                    if (policy.value == expected) progress.value.report(skips.value) else null
                } ?: continue
                try {
                    client.reportBackup(expected.owner, expected.revision, report)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    // The next status supersedes this snapshot. Never expose private errors.
                }
                delay(5_000)
            }
        }
    }

    @Synchronized
    fun skip(expected: BackupPolicy, file: CameraFile) {
        if (policy.value != expected || progress.value.issues.none { it.file == file }) return
        saveSkips(expected, skips.value.skip(file))
    }

    @Synchronized
    fun restore(expected: BackupPolicy, all: Boolean) {
        if (policy.value != expected) return
        saveSkips(expected, skips.value.restore(progress.value.issues.map { it.file.identity }.toSet(), all))
    }

    private fun saveSkips(expected: BackupPolicy, next: BackupSkips) {
        skips.value = next
        prefs.edit().putString("skips", next.encode()).apply()
        reports.trySend(expected)
    }

    @Synchronized
    fun save(next: BackupPolicy) {
        if (app.client?.let(next::current) != true) return
        val previous = policy.value
        if (previous?.partition != next.partition) {
            lastCheck.value = 0
            lastVerified.value = 0
            history.value = BackupHistory()
            skips.value = BackupSkips()
        }
        prefs.edit().clear()
            .putString("server", next.server).putString("device", next.device)
            .putString("owner", next.owner).putLong("revision", next.revision)
            .putStringSet("folders", next.selection.folders).putBoolean("videos", next.selection.videos)
            .putLong("since", next.selection.since).putBoolean("wifi", next.wifi)
            .putBoolean("charging", next.charging).putBoolean("paused", next.paused)
            .putString("access", next.access.name).putString("token", next.token)
            .putLong("last", lastCheck.value).putLong("verified", lastVerified.value)
            .putString("skips", skips.value.encode()).putString("checks", history.value.encode()).apply()
        policy.value = next
        val keep = previous?.partition == next.partition && previous.selection == next.selection && previous.access == next.access
        progress.value = (if (keep) progress.value else BackupProgress("")).copy(
            message = next.waiting(app) ?: "Waiting for Android",
            state = next.waitState(app) ?: "running",
            fraction = 0f,
        )
        reports.trySend(next)
        if (next.paused) {
            cancel()
        } else {
            val recurring = PeriodicWorkRequestBuilder<CameraBackupWorker>(1, TimeUnit.HOURS)
                .setInitialDelay(1, TimeUnit.HOURS)
                .setInputData(workDataOf("token" to next.token))
                .setConstraints(next.constraints()).build()
            manager.enqueueUniquePeriodicWork(PERIODIC, ExistingPeriodicWorkPolicy.CANCEL_AND_REENQUEUE, recurring)
            checkNow(next)
        }
    }

    @Synchronized
    fun checkNow(expected: BackupPolicy, foreground: Boolean = true) {
        if (policy.value != expected || expected.paused) return
        expected.waitState(app)?.let { waiting ->
            progress.value = progress.value.copy(state = waiting, fraction = 0f)
            reports.trySend(expected)
        }
        val request = OneTimeWorkRequestBuilder<CameraBackupWorker>()
            .setConstraints(expected.constraints())
            .setInputData(workDataOf("token" to expected.token, "visible" to foreground))
            .build()
        manager.enqueueUniqueWork(NOW, if (foreground) ExistingWorkPolicy.REPLACE else ExistingWorkPolicy.KEEP, request)
    }

    @Synchronized
    fun pause(expected: BackupPolicy) {
        if (expected == policy.value) save(expected.copy(paused = true, token = UUID.randomUUID().toString()))
    }

    @Synchronized
    fun clear() {
        policy.value = null
        progress.value = BackupProgress("Off")
        lastCheck.value = 0
        history.value = BackupHistory()
        skips.value = BackupSkips()
        lastVerified.value = 0
        prefs.edit().clear().apply()
        cancel()
        manifest.clear()
    }

    @Synchronized
    fun publish(expected: BackupPolicy, value: BackupProgress, finished: Boolean = false) {
        if (policy.value != expected) return
        progress.value = value
        reports.trySend(expected)
        if (finished) {
            val now = System.currentTimeMillis()
            if (value.done == value.total) lastCheck.value = now
            history.value = history.value.add(now, value.report(skips.value))
            prefs.edit().putLong("last", lastCheck.value).putString("checks", history.value.encode()).apply()
        }
    }

    fun filed(expected: BackupPolicy) = manifest.filed(expected)

    @Synchronized
    fun record(expected: BackupPolicy, file: CameraFile, key: String, hash: String, state: TransferStatus) {
        if (policy.value != expected) return
        manifest.record(expected, file, key, hash, state)
        if (state.itemId != null) {
            lastVerified.value = System.currentTimeMillis()
            prefs.edit().putLong("verified", lastVerified.value).apply()
        }
    }

    private fun cancel() {
        manager.cancelUniqueWork(PERIODIC)
        manager.cancelUniqueWork(NOW)
    }

    private fun BackupPolicy.constraints() = Constraints.Builder()
        .setRequiredNetworkType(if (wifi) NetworkType.UNMETERED else NetworkType.CONNECTED)
        .setRequiresCharging(charging)
        .build()

    private companion object {
        const val NOW = "camera-backup-now"
        const val PERIODIC = "camera-backup-recurring"
    }
}
