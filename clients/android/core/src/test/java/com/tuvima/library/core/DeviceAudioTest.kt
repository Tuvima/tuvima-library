package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Test

class DeviceAudioTest {
    private val declared = listOf("aac", "ac3", "eac3", "opus")

    @Test
    fun aDeviceWithNoDolbyListsOnlyTheOtherSound() =
        assertEquals(listOf("aac", "opus"), DeviceAudio.playable(declared, { false }, { false }))

    @Test
    fun aDecoderOrASoundSystemThatAcceptsDolbyKeepsIt() {
        assertEquals(listOf("aac", "ac3", "opus"), DeviceAudio.playable(declared, { it == "ac3" }, { false }))
        assertEquals(listOf("aac", "eac3", "opus"), DeviceAudio.playable(declared, { false }, { it == "eac3" }))
    }
}
