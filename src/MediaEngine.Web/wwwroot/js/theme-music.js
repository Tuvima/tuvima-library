// Theme music (spec small-extras D3): a short tune played softly on a title's page.
// It plays through the Web Audio API (the file is read once, decoded and looped), not a media element, so the browser never lists it
// among the media controls on a phone's lock screen or notification shade, and it never takes over the media keys. Nothing is stored.
// A browser that blocks sound until the person has touched the page leaves the tune silent ("blocked"); the speaker button starts it.

const fadeSeconds = 1.2;
let context = null;
let gain = null;
let source = null;
let level = 0.25;
let wantSound = false;
let token = 0;

function ramp(target) {
    if (!context || !gain) {
        return;
    }
    const now = context.currentTime;
    gain.gain.cancelScheduledValues(now);
    gain.gain.setValueAtTime(gain.gain.value, now);
    gain.gain.linearRampToValueAtTime(target, now + fadeSeconds);
}

function onVisibility() {
    if (!context) {
        return;
    }
    if (document.hidden) {
        context.suspend().catch(() => { /* the page is going away; nothing to keep */ });
    } else if (wantSound) {
        context.resume().catch(() => { /* still blocked; the speaker button starts it */ });
    }
}

// Starts the tune at the given volume (0 to 1). Returns "playing", "blocked" (the browser wants a touch first) or "failed".
export async function start(url, volume) {
    stopNow();
    const mine = ++token;
    level = Math.min(1, Math.max(0, Number(volume) || 0.25));
    try {
        const response = await fetch(url, { credentials: 'same-origin' });
        if (!response.ok) {
            return 'failed';
        }
        const bytes = await response.arrayBuffer();
        if (mine !== token) {
            return 'failed';
        }
        const ContextType = globalThis.AudioContext || globalThis.webkitAudioContext;
        if (!ContextType) {
            return 'failed';
        }
        context = new ContextType();
        const buffer = await context.decodeAudioData(bytes);
        if (mine !== token) {
            stopNow();
            return 'failed';
        }
        gain = context.createGain();
        gain.gain.value = 0;
        gain.connect(context.destination);
        source = context.createBufferSource();
        source.buffer = buffer;
        source.loop = true;
        source.connect(gain);
        source.start();
        document.addEventListener('visibilitychange', onVisibility);
        wantSound = true;
        try { await context.resume(); } catch { /* checked below */ }
        if (context.state !== 'running') {
            wantSound = false;
            return 'blocked';
        }
        ramp(level);
        return 'playing';
    } catch {
        stopNow();
        return 'failed';
    }
}

// Mutes or unmutes. Unmuting from a button press is the touch a blocked browser was waiting for. Returns true when sound is on.
export async function setMuted(muted) {
    if (!context || !gain) {
        return false;
    }
    if (muted) {
        wantSound = false;
        ramp(0);
        return false;
    }
    try { await context.resume(); } catch { return false; }
    wantSound = context.state === 'running';
    if (wantSound) {
        ramp(level);
    }
    return wantSound;
}

function stopNow() {
    token++;
    wantSound = false;
    document.removeEventListener('visibilitychange', onVisibility);
    try { source?.stop(); } catch { /* it had not started */ }
    source = null;
    gain = null;
    if (context) {
        context.close().catch(() => { /* already closed */ });
        context = null;
    }
}

// Fades the tune out and ends it (playback started, or the page was left). A tune still loading is cancelled.
export function stop() {
    if (!context || !gain) {
        stopNow();
        return;
    }
    ramp(0);
    const mine = ++token;
    setTimeout(() => {
        // A newer start or stop has taken over by then; it ended this tune itself.
        if (mine === token) {
            stopNow();
        }
    }, fadeSeconds * 1000 + 100);
}
