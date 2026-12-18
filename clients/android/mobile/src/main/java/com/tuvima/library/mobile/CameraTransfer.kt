package com.tuvima.library.mobile

import com.tuvima.library.core.TransferStatus
import java.io.InputStream
import java.security.MessageDigest

internal class ChangedOriginal : Exception()

internal suspend fun originalDigest(stream: InputStream, expected: Long, check: suspend () -> Unit): String {
    val sha = MessageDigest.getInstance("SHA-256")
    val buffer = ByteArray(256 * 1024)
    var size = 0L
    while (true) {
        check()
        val length = stream.read(buffer)
        if (length == -1) break
        size += length
        if (size > expected) throw ChangedOriginal()
        sha.update(buffer, 0, length)
    }
    if (size != expected) throw ChangedOriginal()
    return sha.digest().joinToString("") { "%02x".format(it) }
}

// The server verifies the full digest at commit, including the prefix already stored.
internal suspend fun sendOriginal(
    stream: InputStream,
    expected: Long,
    start: TransferStatus,
    verify: suspend () -> Unit,
    append: suspend (Long, ByteArray) -> TransferStatus,
    complete: suspend () -> TransferStatus,
    acknowledge: (TransferStatus) -> Unit,
) {
    check(start.offset in 0..expected && (start.itemId == null || start.offset == expected))
    verify()
    acknowledge(start)
    if (start.itemId != null) return

    var remaining = start.offset
    while (remaining > 0) {
        val skipped = stream.skip(remaining)
        if (skipped == 0L) {
            if (stream.read() < 0) throw ChangedOriginal()
            remaining--
        } else remaining -= skipped
    }

    var offset = start.offset
    while (offset < expected) {
        val chunk = ByteArray(minOf(expected - offset, 4L * 1024 * 1024).toInt())
        var used = 0
        while (used < chunk.size) {
            val n = stream.read(chunk, used, chunk.size - used)
            if (n <= 0) throw ChangedOriginal()
            used += n
        }
        verify()
        val result = append(offset, chunk)
        offset += used
        check(result.id == start.id && result.offset == offset && result.itemId == null)
        acknowledge(result)
    }
    if (stream.read() != -1) throw ChangedOriginal()
    verify()
    val receipt = complete()
    check(receipt.id == start.id && receipt.offset == expected && receipt.itemId != null)
    acknowledge(receipt)
}
