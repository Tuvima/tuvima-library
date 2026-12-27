package com.tuvima.library.core

import org.json.JSONArray
import org.junit.Assert.*
import org.junit.Test

class BeaconDeviceTest {
    @Test fun confirmedPositionAndSessionBoundary() {
        val owner = ProfileBinding("owner", 1)
        val device = BeaconDevice.read(owner, JSONArray("""[{"deviceId":"tv","client":"screen","assetId":"cut","playbackState":"paused","durationSeconds":120,"positionSeconds":30}]""")).single()
        assertEquals("tv", device.request(null).getString("device"))
        assertFalse(device.request(null).has("seconds"))
        assertFalse(device.copy(duration = 0.0).request(null).has("percent"))
        assertFalse(device.copy(seconds = 130.0).request(null).has("percent"))
        assertFalse(device.request(null).has("reveal"))
        assertTrue(device.sameSession(device.copy(seconds = 1.0)))
        assertFalse(device.sameSession(device.copy(asset = "other")))
        assertFalse(device.sameSession(device.copy(binding = owner.copy(epoch = 2))))
    }
}
