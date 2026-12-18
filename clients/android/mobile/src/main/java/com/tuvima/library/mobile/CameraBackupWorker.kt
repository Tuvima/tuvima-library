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
            fun report(message: String, retry: Boolean, state: String = "retry"): Result {
                queue.publish(policy, queue.progress.value.copy(message = message, state = state, fraction = 0f))
                return if (retry) Result.retry() else Result.success()
            }
            try {
                policy.waiting(app)?.let { return@withLock report(it, false, policy.waitState(app) ?: "retry") }
                if (!policy.authorized(client.backupAssignment())) {
                    queue.pause(policy)
                    return@withLock Result.success()
                }
                upload(client, policy)
                Result.success()
            } catch (cancelled: CancellationException) {
                // WorkManager can stop a run if connectivity or power changes mid-transfer.
                report(policy.waiting(app) ?: "Waiting for Android", false, policy.waitState(app) ?: "retry")
                throw cancelled
            } catch (blocked: Waiting) {
                report(blocked.reason, false, policy.waitState(app) ?: "retry")
            } catch (_: SecurityException) {
                report("Check Android access to photos and original locations.", false, "permission")
            } catch (error: TuvimaHttpException) {
                when (error.statusCode) {
                    401, 403 -> report("Backup access changed. Review this phone in Devices.", false)
                    409, 404 -> report("Checking the destination and interrupted transfer again.", true)
                    507 -> report("Library storage is full.", false, "storage")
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
        queue.publish(policy, queue.progress.value.copy(message = "Checking originals…", state = "running"))
        val files = policy.selection.files(app.cameraRoll(policy.selection.videos))
        val filed = queue.filed(policy).toMutableMap()
        val items = cameraItems(files)
        val pending = items.filter { it.outstanding(filed).isNotEmpty() }
        if (pending.isNotEmpty() && (inputData.getBoolean("visible", false) ||
                pending.sumOf { it.outstanding(filed).sumOf(CameraFile::bytes) } > 256L * 1024 * 1024)) {
            try {
                setForeground(getForegroundInfo())
            } catch (_: IllegalStateException) {
                // Android may restrict starting a foreground service. Regular worker time limits then apply.
            }
        }
        var done = items.size - pending.size
        val failures = mutableListOf<BackupIssue>()
        var snapshot = emptyList<BackupIssue>()
        fun progress(text: String, fraction: Float = 0f, state: String = "running"): BackupProgress {
            if (snapshot.size != failures.size) snapshot = failures.toList()
            return BackupProgress(text, items.size, done, fraction, snapshot, state)
        }

        for (item in pending) {
            guard()
            val outstanding = item.outstanding(filed)
            val skipped = outstanding.firstOrNull { it.identity in queue.skips.value.ids }
            if (skipped != null) {
                failures.add(BackupIssue(skipped, "Waiting for retry"))
                continue
            }
            var current = outstanding.first()
            try {
                for (file in outstanding) {
                    current = file
                    guard()
                    queue.publish(policy, progress("Checking original…"))
                    val hash = app.openOriginal(file).use {
                        originalDigest(it, file.bytes) { currentCoroutineContext().ensureActive() }
                    }
                    guard()
                    val start = client.resumeBackup(
                        file.name, file.bytes, hash, policy.owner, policy.revision, item.companionOf(file, filed),
                    )
                    val key = item.receiptKey(file)
                    val part = item.resources.size - item.outstanding(filed).size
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
                                queue.record(policy, file, key, hash, it)
                                val fraction = (part + it.offset.toFloat() / file.bytes) / item.resources.size
                                queue.publish(policy, progress("Backing up originals…", fraction.coerceAtMost(1f)))
                            },
                        )
                    }
                    filed[key] = hash
                }
                done++
            } catch (_: MissingBackupReceipt) {
                failures.add(BackupIssue(current, "Library receipt missing or did not match this original"))
            } catch (_: ChangedOriginal) {
                failures.add(BackupIssue(current, "Original changed"))
            } catch (_: FileNotFoundException) {
                failures.add(BackupIssue(current, "Original unavailable"))
            } catch (_: UnsupportedOperationException) {
                failures.add(BackupIssue(current, "Android cannot supply the original"))
            } catch (error: TuvimaHttpException) {
                val reason = when (error.statusCode) {
                    413 -> "File too large"
                    415 -> "Unsupported file format"
                    400, 422 -> "Library rejected this original"
                    409 -> if (current != item.primary) "Cannot confirm the original in Library" else throw error
                    else -> throw error
                }
                failures.add(BackupIssue(current, reason))
            } catch (error: IOException) {
                failures.add(BackupIssue(current, "Interrupted · Progress saved"))
                queue.publish(policy, progress("Transfer interrupted", state = "retry"))
                throw error
            }
        }
        guard()
        val status = if (failures.isEmpty()) "Up to date" else "Review incomplete items in Backup queue."
        queue.publish(policy, progress(status, state = "idle"), finished = true)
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
