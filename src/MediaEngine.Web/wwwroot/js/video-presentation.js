// Local pointer presentation and actual-playing clock; the controller remains the transport owner.
const states = new WeakMap();
const clock = () => performance.now();
// Slow-connection detection (issue 1489). The pure rules sit here, away from the page, so they can be tested on their own.
// Stalls are counted only while the film is meant to be playing: not in the first few seconds after a start, not just after a seek,
// and not again for a while after one report. Two stalls within a minute, or one long stall, say the connection cannot keep up.
export const stallRules = { graceMs: 5000, windowMs: 60000, longMs: 8000, quietMs: 90000, seekMs: 3000 };
export function createStallTracker(rules = stallRules) {
    let startedAt = Infinity, ignoreUntil = 0, quietUntil = 0, open = null, stalls = [];
    const fire = (now, reason, first) => { stalls = []; open = null; quietUntil = now + rules.quietMs; return { reason, since: first.at, mark: first.mark }; };
    return {
        reset(now) { startedAt = now; ignoreUntil = 0; open = null; stalls = []; },
        seeking(now) { ignoreUntil = Math.max(ignoreUntil, now + rules.seekMs); open = null; },
        waiting(now, playing, mark) {
            if (!playing || now < startedAt + rules.graceMs || now < ignoreUntil || now < quietUntil || open) return null;
            open = { at: now, mark };
            stalls = stalls.filter(stall => now - stall.at <= rules.windowMs); stalls.push(open);
            return stalls.length >= 2 ? fire(now, 'repeated', stalls[0]) : null;
        },
        resumed() { open = null; },
        tick(now, playing) {
            if (!playing) { open = null; return null; }
            return open && now >= quietUntil && now - open.at >= rules.longMs ? fire(now, 'long', open) : null;
        },
    };
}
// The browser's own idea of its speed (Chrome rounds it and stops near 10, so 9 or more means unknown or fast).
export function seedDownlink(downlink) { return Number.isFinite(downlink) && downlink > 0 && downlink < 9 ? downlink : null; }
export function connectionDownlink() { return seedDownlink(globalThis.navigator?.connection?.downlink); }
// Megabits per second from the transfer sizes of the stream's own requests that finished since the stall window began; null when there is nothing to go on.
export function transferMbps(entries, matches, sinceMs, nowMs) {
    let bytes = 0;
    for (const entry of entries || []) if (matches(entry.name) && entry.responseEnd >= sinceMs && entry.transferSize > 0) bytes += entry.transferSize;
    const seconds = (nowMs - sinceMs) / 1000;
    return bytes > 0 && seconds > 0 ? bytes * 8 / 1e6 / seconds : null;
}
// How many seconds of film the buffer gained for each second the window lasted; the host turns it into a speed with the stream's bitrate.
export function bufferGrowthPerSecond(bufferedBefore, bufferedNow, seconds) {
    const growth = bufferedNow - bufferedBefore;
    return Number.isFinite(growth) && growth >= 0 && seconds > 0 ? growth / seconds : null;
}
export function attach(host, video, owner) {
    if (!host || !video || states.has(host)) return;
    const state = { host, video, owner, visible: false, stalled: false, binding: null, last: clock(), listeners: [] };
    const listen = (target, name, fn, options) => { target.addEventListener(name, fn, options); state.listeners.push(() => target.removeEventListener(name, fn, options)); };
    const report = (method, ...args) => { try { owner.invokeMethodAsync(method, ...args)?.catch(() => {}); } catch (_) {} };
    const source = () => video.dataset.playbackSource || video.currentSrc || video.src;
    const fullscreen = () => report('HandleFullscreenChanged', document.fullscreenElement === host || document.webkitFullscreenElement === host || !!video.webkitDisplayingFullscreen);
    listen(document, 'fullscreenchange', fullscreen);
    listen(document, 'webkitfullscreenchange', fullscreen);
    listen(video, 'webkitbeginfullscreen', () => report('HandleFullscreenChanged', true));
    listen(video, 'webkitendfullscreen', () => report('HandleFullscreenChanged', false));
    const pictureInPicture = active => {
        const captured = state.binding;
        if (!captured || video.dataset.playbackAssetId !== captured.asset
            || Number(video.dataset.playbackRequestVersion) !== captured.request || source() !== captured.source) return;
        report('HandlePictureInPictureChanged', captured.profile, captured.work, captured.asset, captured.request, active);
    };
    listen(video, 'enterpictureinpicture', () => pictureInPicture(true));
    listen(video, 'leavepictureinpicture', () => pictureInPicture(false));
    listen(video, 'waiting', () => { state.stalled = true; });
    listen(video, 'stalled', () => { state.stalled = true; });
    listen(video, 'playing', () => { state.stalled = false; state.last = clock(); });
    listen(video, 'canplay', () => { state.stalled = false; state.last = clock(); });
    listen(document, 'visibilitychange', () => { state.last = clock(); });
    listen(video, 'ended', () => {
        const captured = state.binding;
        if (!captured || !video.ended || video.dataset.playbackAssetId !== captured.asset
            || Number(video.dataset.playbackRequestVersion) !== captured.request
            || source() !== captured.source || (video._tuvimaHls || null) !== captured.hls) return;
        // Capture immutable loaded-source identity before crossing the asynchronous .NET boundary.
        report('HandleNativeVideoEnded', captured.profile, captured.work, captured.asset, captured.request);
    });
    const bufferedEnd = () => { try { const ranges = video.buffered; return ranges && ranges.length ? ranges.end(ranges.length - 1) : 0; } catch (_) { return 0; } };
    const meantToPlay = () => !video.paused && !video.ended && !video.seeking && !document.hidden;
    const slowConnection = trigger => {
        const captured = state.binding;
        if (!captured || video.dataset.playbackAssetId !== captured.asset || Number(video.dataset.playbackRequestVersion) !== captured.request
            || source() !== captured.source || (video._tuvimaHls || null) !== captured.hls) return;
        const hls = video._tuvimaHls, now = clock();
        const hlsMbps = hls && Number.isFinite(hls.bandwidthEstimate) && hls.bandwidthEstimate > 0 ? hls.bandwidthEstimate / 1e6 : null;
        // Direct playback: how fast the buffer grew over the window, then the transfer sizes of the stream's own requests.
        const seconds = (now - trigger.since) / 1000;
        const ratio = hlsMbps === null ? bufferGrowthPerSecond(trigger.mark?.buffered ?? 0, bufferedEnd(), seconds) : null;
        const path = (source() || '').split('?')[0];
        const timing = hlsMbps === null && typeof performance.getEntriesByType === 'function'
            ? transferMbps(performance.getEntriesByType('resource'), name => !!path && String(name).split('?')[0].endsWith(path.replace(/^https?:\/\/[^/]+/, '')), trigger.since, now) : null;
        if (hlsMbps === null && ratio === null && timing === null) return;
        report('HandleSlowConnection', captured.profile, captured.work, captured.asset, captured.request, hlsMbps, ratio, timing);
    };
    const tracker = createStallTracker();
    state.tracker = tracker;
    listen(video, 'waiting', () => { const found = tracker.waiting(clock(), meantToPlay(), { buffered: bufferedEnd() }); if (found) slowConnection(found); });
    listen(video, 'seeking', () => tracker.seeking(clock()));
    listen(video, 'seeked', () => tracker.seeking(clock()));
    listen(video, 'playing', () => tracker.resumed());
    listen(video, 'canplay', () => tracker.resumed());
    state.timer = setInterval(() => {
        const now = clock(), elapsed = (now - state.last) / 1000; state.last = now;
        const longStall = tracker.tick(now, meantToPlay()); if (longStall) slowConnection(longStall);
        const captured = state.binding;
        if (captured && state.visible && !video.paused && !video.ended && video.readyState >= 2 && !state.stalled && !video.error && !document.hidden)
            report('HandleEndCardTick', captured.profile, captured.work, captured.asset, captured.request, Math.min(1.5, elapsed));
    }, 1000);
    state.source = source;
    states.set(host, state);
}
// What the player knows when the video element reports an error: the adaptive player's own reason, and its speed estimate.
export function errorSample(host) {
    const state = states.get(host), video = state?.video; if (!video) return null;
    const hls = video._tuvimaHls;
    // The reason is read once: a later error on this element must not be mistaken for the one before it.
    const detail = video.dataset.playbackError || null; delete video.dataset.playbackError;
    return { detail, hlsMbps: hls && Number.isFinite(hls.bandwidthEstimate) && hls.bandwidthEstimate > 0 ? hls.bandwidthEstimate / 1e6 : null };
}
export function bindSource(host, profile, work, asset, request) {
    const state = states.get(host); if (!state) return;
    if (state.binding?.asset !== asset || state.binding?.request !== Number(request) || state.binding?.profile !== profile) { state.last = clock(); state.tracker?.reset(clock()); }
    state.binding = { profile, work, asset, request: Number(request), source: state.source(), hls: state.video._tuvimaHls || null };
    state.video._tuvimaVideoBinding = state.binding;
    window.listenPlayback?.synchronizeCaptionSelection?.(state.video);
}
export function update(host, visible) {
    const state = states.get(host); if (!state) return;
    if (state.visible !== visible) state.last = clock();
    state.visible = visible;
}
export function detach(host) {
    const state = states.get(host); if (!state) return;
    clearInterval(state.timer); state.listeners.forEach(remove => remove()); delete state.video._tuvimaVideoBinding; states.delete(host);
}
