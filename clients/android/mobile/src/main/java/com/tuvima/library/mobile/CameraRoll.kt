package com.tuvima.library.mobile

import android.Manifest.permission
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build.VERSION.SDK_INT
import android.os.Bundle
import android.provider.MediaStore
import android.provider.MediaStore.MediaColumns
import java.io.File
import java.io.FileNotFoundException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

internal fun photoPermissions(videos: Boolean) = buildList {
    if (SDK_INT >= 33) {
        add(permission.READ_MEDIA_IMAGES)
        if (videos) add(permission.READ_MEDIA_VIDEO)
    } else add(permission.READ_EXTERNAL_STORAGE)
    if (SDK_INT >= 34) add(permission.READ_MEDIA_VISUAL_USER_SELECTED)
    if (SDK_INT >= 29) add(permission.ACCESS_MEDIA_LOCATION)
}.toTypedArray()

internal enum class RollAccess { None, Limited, Full }

internal fun Context.rollAccess(videos: Boolean): RollAccess {
    fun granted(name: String) = checkSelfPermission(name) == PackageManager.PERMISSION_GRANTED
    if (SDK_INT >= 29 && !granted(permission.ACCESS_MEDIA_LOCATION)) return RollAccess.None
    if (SDK_INT < 33) return if (granted(permission.READ_EXTERNAL_STORAGE)) RollAccess.Full else RollAccess.None
    return when {
        granted(permission.READ_MEDIA_IMAGES) && (!videos || granted(permission.READ_MEDIA_VIDEO)) -> RollAccess.Full
        SDK_INT >= 34 && granted(permission.READ_MEDIA_VISUAL_USER_SELECTED) -> RollAccess.Limited
        else -> RollAccess.None
    }
}

internal data class CameraFile(
    val uri: String,
    val version: String,
    val folder: String,
    val name: String,
    val bytes: Long,
    val added: Long,
    val video: Boolean,
    val captured: Long? = null,
) {
    val identity get() = "$uri@$version"
    val logicalItem get() = "$folder/${name.substringBeforeLast('.')}@${captured ?: added}"
}

internal data class CameraSelection(
    val folders: Set<String>,
    val videos: Boolean,
    val since: Long,
) {
    fun files(roll: List<CameraFile>) = roll.filter {
        it.folder in folders && (!it.video || videos) &&
            (since == 0L || (it.added > since && (it.captured ?: it.added) > since))
    }.distinctBy { it.identity }
}

internal fun Context.openOriginal(file: CameraFile) = Uri.parse(file.uri).let {
    val uri = if (SDK_INT >= 29) MediaStore.setRequireOriginal(it) else it
    if (SDK_INT >= 31) {
        // Request unredacted bytes and opt out of Android's compatible media transcoding.
        val options = Bundle().apply { putBoolean(MediaStore.EXTRA_ACCEPT_ORIGINAL_MEDIA_FORMAT, true) }
        val descriptor = contentResolver.openTypedAssetFileDescriptor(uri, "*/*", options)
            ?: throw FileNotFoundException()
        try {
            descriptor.createInputStream()
        } catch (failure: Exception) {
            descriptor.close()
            throw failure
        }
    } else contentResolver.openInputStream(uri) ?: throw FileNotFoundException()
}

// A media ID is unique only within its volume and database lifetime. Include the database
// version and per-row generation so remounts, MediaStore rebuilds and edits invalidate old receipts.
internal suspend fun Context.cameraRoll(videos: Boolean, only: CameraFile? = null): List<CameraFile> {
    val files = mutableListOf<CameraFile>()
    val volumes = if (SDK_INT >= 29) MediaStore.getExternalVolumeNames(this) else setOf("external")
    val requested = only?.let { Uri.parse(it.uri) }
    val columns = buildList {
        add(MediaColumns._ID)
        add(MediaColumns.DISPLAY_NAME)
        add(MediaColumns.SIZE)
        add(MediaColumns.DATE_ADDED)
        add(MediaColumns.DATE_MODIFIED)
        add(if (SDK_INT >= 29) MediaColumns.RELATIVE_PATH else MediaColumns.DATA)
        add(MediaStore.Images.ImageColumns.DATE_TAKEN)
        if (SDK_INT >= 30) add(MediaColumns.GENERATION_MODIFIED)
    }.toTypedArray()
    val selection = when {
        SDK_INT >= 30 -> "is_pending=0 AND is_trashed=0"
        SDK_INT >= 29 -> "is_pending=0"
        else -> null
    }
    for (volume in volumes) {
        if (requested != null && volume != requested.pathSegments.firstOrNull()) continue
        val store = if (SDK_INT >= 30) MediaStore.getVersion(this, volume) else MediaStore.getVersion(this)
        for (video in listOf(false, true)) {
            if ((video && !videos) || (only != null && video != only.video)) continue
            val base = if (video) MediaStore.Video.Media.getContentUri(volume) else MediaStore.Images.Media.getContentUri(volume)
            val cursor = contentResolver.query(requested ?: base, columns, selection, null, null)
                ?: throw FileNotFoundException()
            cursor.use {
                while (it.moveToNext()) {
                    currentCoroutineContext().ensureActive()
                    val uri = ContentUris.withAppendedId(base, it.getLong(0)).toString()
                    val name = it.getString(1) ?: continue
                    val bytes = it.getLong(2)
                    val added = it.getLong(3)
                    val modified = it.getLong(4)
                    val path = it.getString(5) ?: continue
                    val folder = if (SDK_INT >= 29) path.trimEnd('/') else File(path).parent ?: continue
                    val captured = (it.getLong(6) / 1000).takeIf { time -> time > 0L }
                    val generation = if (SDK_INT >= 30) it.getLong(7) else 0
                    val version = "$store:$generation:$added:$modified:$bytes"
                    if (bytes > 0) files.add(CameraFile(uri, version, "$volume/$folder", name, bytes, added, video, captured))
                }
            }
        }
    }
    return files.sortedBy { it.added }
}
