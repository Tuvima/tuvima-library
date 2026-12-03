// live-tv-player.js — Tuvima Library
// The video element of the Live TV player (spec live-tv-and-dvr WP6). The Engine packages a channel as a growing HLS playlist; hls.js (loaded on
// first use by tuvima-lazy.js) or the browser itself plays it. This module only attaches the address, reads where the picture is inside what
// the Engine holds, and moves it: pause and play, back or forward by seconds, and "Live" (the live edge). Which seconds are allowed, the badge and
// the buttons are the component's; nothing here talks to the Engine.

const attached = new WeakMap();

function nativeHls(video) {
    return video.canPlayType('application/vnd.apple.mpegurl') !== '';
}

function mayUseHlsJs() {
    return !!(window.MediaSource || window.ManagedMediaSource || window.WebKitMediaSource);
}

// Attaches the playlist address once; asking again with the same address does nothing, with a new one swaps it.
export async function attach(video, url) {
    if (!video || !url) return false;
    const current = attached.get(video);
    if (current && current.url === url) return true;
    release(video);

    const entry = { url, hls: null };
    attached.set(video, entry);
    if (mayUseHlsJs()) {
        try {
            await window.tuvimaLazy.loadHls();
        } catch (error) {
            console.error('Video player library failed to load.', error);
            attached.delete(video);
            return false;
        }
        if (attached.get(video) !== entry) return false;
        if (window.Hls && window.Hls.isSupported()) {
            const hls = new window.Hls({ enableWorker: true, lowLatencyMode: false, backBufferLength: Infinity });
            entry.hls = hls;
            hls.on(window.Hls.Events.ERROR, (_, data) => {
                if (data.fatal) {
                    video.dataset.liveError = data.details || 'stream';
                    video.dispatchEvent(new Event('error'));
                }
            });
            hls.loadSource(url);
            hls.attachMedia(video);
            return true;
        }
    }

    if (nativeHls(video)) {
        video.src = url;
        video.load();
        return true;
    }

    attached.delete(video);
    return false;
}

// Where the picture is, in seconds of the stream: the first and last second held, the current one and whether it is paused.
export function state(video) {
    if (!video) return null;
    const ranges = video.seekable;
    const hasRange = ranges && ranges.length > 0;
    const start = hasRange ? ranges.start(0) : 0;
    const end = hasRange ? ranges.end(ranges.length - 1) : 0;
    return {
        start,
        end,
        position: video.currentTime || 0,
        paused: !!video.paused,
        ended: !!video.ended,
        failed: !!video.error || !!video.dataset.liveError,
    };
}

export async function play(video) {
    if (!video) return false;
    try {
        await video.play();
        return true;
    } catch (error) {
        // A browser may refuse a start that no one asked for; the person presses Play.
        console.debug('Live TV play was refused.', error);
        return false;
    }
}

export function pause(video) {
    if (video) video.pause();
}

// Moves by a number of seconds (negative goes back), never before the first second held or past the live edge.
export function seekBy(video, seconds) {
    const s = state(video);
    if (!s) return;
    video.currentTime = Math.min(s.end, Math.max(s.start, s.position + seconds));
}

// Moves to a second counted from the first second held (the moment the viewer tuned in).
export function seekTo(video, secondsFromStart) {
    const s = state(video);
    if (!s) return;
    video.currentTime = Math.min(s.end, Math.max(s.start, s.start + secondsFromStart));
}

// The live edge: a few seconds inside the end, so the player does not stall waiting for the next piece.
export function goLive(video) {
    const s = state(video);
    if (!s) return;
    video.currentTime = Math.max(s.start, s.end - 3);
}

// A fresh address for the same stream (the old one is close to expiring): swap it in and return to the same place, paused or playing as before.
export async function swap(video, url) {
    if (!video || !url) return false;
    const before = state(video);
    const offset = before ? Math.max(0, before.position - before.start) : 0;
    const wasPaused = before ? before.paused : false;
    const ok = await attach(video, url);
    if (!ok) return false;
    video.addEventListener('loadedmetadata', () => {
        seekTo(video, offset);
        if (!wasPaused) play(video);
    }, { once: true });
    return true;
}

export function release(video) {
    if (!video) return;
    const entry = attached.get(video);
    attached.delete(video);
    if (entry && entry.hls) entry.hls.destroy();
    video.pause();
    delete video.dataset.liveError;
    video.removeAttribute('src');
    video.load();
}
