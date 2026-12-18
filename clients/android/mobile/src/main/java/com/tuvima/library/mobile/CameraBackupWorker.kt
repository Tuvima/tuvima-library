package com.tuvima.library.mobile

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.content.pm.ServiceInfo
import android.os.Build
import androidx.work.CoroutineWorker
import androidx.work.ForegroundInfo
import androidx.work.WorkerParameters
import com.tuvima.library.core.MissingBackupReceipt
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import java.io.FileNotFoundException
import java.io.IOException
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

class CameraBackupWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    private val app = applicationContext as TuvimaMobileApplication
    private val queue = app.cameraBackup

    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        queue.lock.withLock {
            val policy = queue.policy.value ?: return@withLock Result.success()
            val client = app.client ?: return@withLock Result.success()
            if (policy.token != inputData.getString("token") || policy.paused || !policy.current(client)) {
                return@withLock Result.success()
            }
            fun report(message: String, retry: Boolean): Result {
                queue.publish(policy, queue.progress.value.copy(message = message))
                return if (retry) Result.retry() else Result.success()
            }
            try {
                policy.waiting(app)?.let { return@withLock report(it, false) }
                if (!policy.authorized(client.backupAssignment())) {
                    queue.pause(policy)
                    return@withLock Result.success()
                }
                upload(client, policy)
                Result.success()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (blocked: Waiting) {
                report(blocked.reason, false)
            } catch (_: SecurityException) {
                report("Check Android access to photos and original locations.", false)
            } catch (error: TuvimaHttpException) {
                when (error.statusCode) {
                    401, 403 -> report("Backup access changed. Review this phone in Devices.", false)
                    409, 404 -> report("Checking the destination and interrupted transfer again.", true)
                    507 -> report("Library storage is full.", false)
                    429 -> report("Library is busy. Will retry automatically.", true)
                    else -> report("Library could not receive the original.", error.statusCode >= 500)
                }
            } catch (_: IOException) {
                report("Cannot reach Library. Will retry automatically.", true)
            } catch (_: Exception) {
                report("Backup interrupted. Check the destination and try again.", true)
            }
        }
    }

    private class Waiting(val reason: String) : Exception()

    private suspend fun upload(client: TuvimaClient, policy: BackupPolicy) {
        suspend fun guard() {
            currentCoroutineContext().ensureActive()
            if (queue.policy.value != policy || app.client !== client || !policy.current(client)) throw Waiting("Paused")
            policy.waiting(app)?.let { throw Waiting(it) }
        }
        queue.publish(policy, BackupProgress("Checking originals…"))
        val files = policy.selection.files(app.cameraRoll(policy.selection.videos))
        val filed = queue.filed(policy)
        val pending = files.filterNot { it.identity in filed }.sortedByDescending { it.uri == inputData.getString("priority") }
        if (pending.isNotEmpty() && (inputData.getBoolean("visible", false) || pending.sumOf { it.bytes } > 256L * 1024 * 1024)) {
            try {
                setForeground(getForegroundInfo())
            } catch (_: IllegalStateException) {
                // Android may restrict starting a foreground service. Regular worker time limits then apply.
            }
        }
        var done = files.size - pending.size
        val failures = mutableMapOf<CameraFile, String>()
        fun progress(text: String, fraction: Float = 0f) = BackupProgress(text, files.size, done, fraction, failures.toMap())

        for (file in pending) {
            guard()
            try {
                queue.publish(policy, progress("Checking original…"))
                val hash = app.openOriginal(file).use {
                    originalDigest(it, file.bytes) { currentCoroutineContext().ensureActive() }
                }
                guard()
                val start = client.resumeBackup(file.name, file.bytes, hash, policy.owner, policy.revision)
                app.openOriginal(file).use { stream ->
                    sendOriginal(
                        stream, file.bytes, start,
                        verify = {
                            guard()
                            val fresh = app.cameraRoll(file.video, only = file).singleOrNull()
                            if (file != fresh) throw ChangedOriginal()
                        },
                        append = { offset, bytes -> client.sendBackupChunk(start.id, offset, bytes) },
                        complete = { client.completeBackup(start.id) },
                        acknowledge = {
                            it.verifyReceipt(hash)
                            queue.record(policy, file, hash, it)
                            queue.publish(policy, progress("Backing up originals…", it.offset.toFloat() / file.bytes))
                        },
                    )
                }
                done++
            } catch (_: MissingBackupReceipt) {
                failures[file] = "Library receipt missing or did not match this original"
            } catch (_: ChangedOriginal) {
                failures[file] = "Original changed"
            } catch (_: FileNotFoundException) {
                failures[file] = "Original unavailable"
            } catch (_: UnsupportedOperationException) {
                failures[file] = "Android cannot supply the original"
            } catch (error: TuvimaHttpException) {
                failures[file] = when (error.statusCode) {
                    413 -> "File too large"
                    415 -> "Unsupported file format"
                    400, 422 -> "Library rejected this original"
                    else -> throw error
                }
            }
        }
        guard()
        val status = if (failures.isEmpty()) "Up to date" else "Some originals changed or could not be filed."
        queue.publish(policy, progress(status), finished = failures.isEmpty())
    }

    override suspend fun getForegroundInfo(): ForegroundInfo {
        val manager = app.getSystemService(NotificationManager::class.java)
        val channel = "camera-backup"
        manager.createNotificationChannel(NotificationChannel(channel, "Photo backup", NotificationManager.IMPORTANCE_LOW))
        val notification = Notification.Builder(app, channel)
            .setContentTitle("Photo backup")
            .setContentText("Backing up originals to Library")
            .setSmallIcon(android.R.drawable.stat_sys_upload)
            .setVisibility(Notification.VISIBILITY_SECRET)
            .setOngoing(true)
            .setProgress(0, 0, true)
            .build()
        return if (Build.VERSION.SDK_INT >= 29) {
            ForegroundInfo(406, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else ForegroundInfo(406, notification)
    }
}
