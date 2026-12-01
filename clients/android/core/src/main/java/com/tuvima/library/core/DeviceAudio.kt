package com.tuvima.library.core

import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.MediaCodecList

/**
 * Which sound formats this device can really play. Dolby Digital and Dolby Digital Plus are not on every phone or television: a device
 * plays them only with a decoder of its own, or by passing them on to a sound system that does. The server sends a file as it is when
 * the app lists its sound, so listing one the device cannot play gives a silent picture.
 */
object DeviceAudio {
    private data class Dolby(val mimeType: String, val encoding: Int)

    private val dolby = mapOf(
        "ac3" to Dolby("audio/ac3", AudioFormat.ENCODING_AC3),
        "eac3" to Dolby("audio/eac3", AudioFormat.ENCODING_E_AC3),
    )

    /** [declared] without the Dolby formats the device can neither decode nor pass on; every other format stays. */
    fun playable(declared: List<String>, canDecode: (String) -> Boolean, canPassOn: (String) -> Boolean): List<String> =
        declared.filter { codec -> codec !in dolby || canDecode(codec) || canPassOn(codec) }

    /** [declared] as this device can play it right now. */
    fun playable(context: Context, declared: List<String>): List<String> {
        val decoders = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            .filter { !it.isEncoder }
            .flatMap { it.supportedTypes.toList() }
            .map { it.lowercase() }
            .toSet()
        val outputs: Array<AudioDeviceInfo> = context.getSystemService(AudioManager::class.java)
            ?.getDevices(AudioManager.GET_DEVICES_OUTPUTS) ?: emptyArray()
        return playable(
            declared,
            canDecode = { dolby.getValue(it).mimeType in decoders },
            canPassOn = { codec -> outputs.any { dolby.getValue(codec).encoding in it.encodings } },
        )
    }
}
