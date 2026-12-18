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
import kotlinx.coroutines.flow.MutableStateFlow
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

    fun waiting(context: Context): String? {
        if (paused) return "Paused"
        if (context.rollAccess(selection.videos) != access) return "Photo access changed. Review your selection."
        val network = context.getSystemService(ConnectivityManager::class.java)
        val active = network.getNetworkCapabilities(network.activeNetwork) ?: return "Waiting for network"
        if (wifi && (!active.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || network.isActiveNetworkMetered)) {
            return "Waiting for unmetered Wi-Fi"
        }
        if (charging && !context.getSystemService(BatteryManager::class.java).isCharging) return "Waiting for power"
        return null
    }
}

internal data class BackupProgress(
    val message: String,
    val total: Int = 0,
    val done: Int = 0,
    val fraction: Float = 0f,
    val failed: Map<CameraFile, String> = emptyMap(),
)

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

    fun filed(policy: BackupPolicy): Set<String> = buildSet {
        readableDatabase.rawQuery(
            "SELECT identity FROM originals WHERE binding=? AND item IS NOT NULL",
            arrayOf(policy.partition),
        ).use { while (it.moveToNext()) add(it.getString(0)) }
    }

    fun record(policy: BackupPolicy, file: CameraFile, digest: String, status: TransferStatus) {
        val row = ContentValues().apply {
            put("binding", policy.partition)
            put("identity", file.identity)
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

    @Synchronized
    fun save(next: BackupPolicy) {
        if (app.client?.let(next::current) != true) return
        if (policy.value?.partition != next.partition) lastCheck.value = 0
        prefs.edit().clear()
            .putString("server", next.server).putString("device", next.device)
            .putString("owner", next.owner).putLong("revision", next.revision)
            .putStringSet("folders", next.selection.folders).putBoolean("videos", next.selection.videos)
            .putLong("since", next.selection.since).putBoolean("wifi", next.wifi)
            .putBoolean("charging", next.charging).putBoolean("paused", next.paused)
            .putString("access", next.access.name).putString("token", next.token)
            .putLong("last", lastCheck.value).apply()
        policy.value = next
        progress.value = BackupProgress(next.waiting(app) ?: "Waiting for Android")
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
    fun checkNow(expected: BackupPolicy, priority: CameraFile? = null, foreground: Boolean = true) {
        if (policy.value != expected || expected.paused) return
        val request = OneTimeWorkRequestBuilder<CameraBackupWorker>()
            .setConstraints(expected.constraints())
            .setInputData(workDataOf("token" to expected.token, "priority" to priority?.uri, "visible" to foreground))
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
        prefs.edit().clear().apply()
        cancel()
        manifest.clear()
    }

    @Synchronized
    fun publish(expected: BackupPolicy, value: BackupProgress, finished: Boolean = false) {
        if (policy.value != expected) return
        progress.value = value
        if (finished) {
            lastCheck.value = System.currentTimeMillis()
            prefs.edit().putLong("last", lastCheck.value).apply()
        }
    }

    fun filed(expected: BackupPolicy) = manifest.filed(expected)

    @Synchronized
    fun record(expected: BackupPolicy, file: CameraFile, hash: String, state: TransferStatus) {
        if (policy.value == expected) manifest.record(expected, file, hash, state)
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
