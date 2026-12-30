// Presentation only: this module never loads, seeks, pauses or owns a media source.
const states = new WeakMap();

// Only read what is currently rendered, on an explicit Lens action. Keep the line local.
export function currentCaption(video) {
    const tracks = Array.from(video?.textTracks || []).filter(track =>
        track.mode === "showing" && (track.kind === "subtitles" || track.kind === "captions"));
    if (tracks.length !== 1) return null;
    const cues = Array.from(tracks[0].activeCues || []).filter(cue =>
        cue.startTime <= video.currentTime && video.currentTime < cue.endTime);
    return cues.map(cue => cue.getCueAsHTML?.()?.textContent || "").join(" ").trim().slice(0, 500) || null;
}
// Unified player v2 D25: while playing the controls fade after three seconds of inactivity. They never fade while a panel is open, a control has
// focus, the pointer is over the controls, a finger is held on one, or the video is paused, still loading, ended or broken. The decision is a pure
// function of those facts so it can be tested without a browser.
export const AUTO_HIDE_MS = 3000;
export function chromeHeld(facts) {
    return !!(facts.panelOpen || facts.holds > 0 || facts.pressing || facts.paused || facts.ended || facts.loading || facts.error
        || facts.controlsHovered || facts.controlFocused);
}
// How long to wait before hiding, or null when the controls must stay.
export function autoHideDelay(facts) { return chromeHeld(facts) ? null : AUTO_HIDE_MS; }

/** A cue with no position of its own is centered across the whole picture (issue: subtitles not centered). A cue that carries a position keeps it. */
export function centerCue(cue, original) {
    if (original.position !== 'auto' && original.position !== undefined) return;
    cue.position = 'auto'; cue.positionAlign = 'auto'; cue.size = 100; cue.align = 'center';
}

/** The seek rail can steer the cues only while it is really on screen, inside the picture: a rail that is not laid out (zero size, or at the very top) would
 *  put the cues above the picture where nothing is drawn, so the words must stay where the browser puts them instead. */
export function railPositionsCues(rail, videoRect) {
    if (!rail) return false;
    const box = rail.getBoundingClientRect();
    if (!(box.width > 0 && box.height >= 0) || !(videoRect.height > 0)) return false;
    return box.top - videoRect.top > videoRect.height * .2 && box.top <= videoRect.top + videoRect.height;
}

export function cueBoundary(picture, railTop) {
    if (Number.isFinite(railTop)) return Math.min(picture.bottom, railTop);
    return picture.bottom - Math.max(0, picture.bottom - picture.top) * 0.065;
}

export function cueLine(railTop, videoRect) { return Math.max(0, Math.min(95, (railTop - videoRect.top - 12) / Math.max(1, videoRect.height) * 100)); }

// Native WebVTT coordinates span the whole element, including the bars around a contained picture.
export function pictureBounds(frame, width, height) {
    const scale = width && height ? Math.min(frame.width / width, frame.height / height) : 0;
    const inset = scale ? (frame.height - height * scale) / 2 : 0;
    return { top: frame.top + inset, bottom: frame.top + frame.height - inset };
}

// StreamEndpoints already applied the viewer's delay to this exact VTT. Use the native track clock once.
export function previewAt(track, time, labels, streamStart = 0) {
    // A restarted HLS stream counts from zero. The managed file still uses film timestamps.
    const filmTime = time + streamStart;
    const cues = track.cues;
    let low = 0, high = cues?.length || 0;
    while (low < high) {
        const middle = Math.floor((low + high) / 2);
        if (cues[middle].startTime <= filmTime) low = middle + 1;
        else high = middle;
    }
    if (!cues?.length) return labels.failed;
    const active = streamStart ? [] : Array.from(track.activeCues || []);
    if (streamStart) {
        for (let i = low - 1; i >= 0 && cues[i].endTime > filmTime; i--) active.unshift(cues[i]);
    }
    if (active.length) return active.map(cue => cue.getCueAsHTML().textContent).join('\n');
    if (low === cues.length) return labels.end;
    const seconds = Math.floor(cues[low].startTime);
    const stamp = [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60]
        .map(value => String(value).padStart(2, '0')).join(':');
    return labels.next + ' ' + stamp;
}

function updatePreview(video) {
    // PlaybackPanel moves its contents to the document body or fullscreen element.
    const preview = document.querySelector('[data-subtitle-preview]');
    if (!preview) return;
    const node = Array.from(video.querySelectorAll('track')).find(item => item.dataset.playbackTrackKey === preview.dataset.subtitlePreview);
    if (!node) return;
    let text = preview.dataset.loading;
    if (node.readyState === 3) text = preview.dataset.failed;
    if (node.readyState === 2 && node.track.mode === 'showing') {
        text = previewAt(node.track, video.currentTime, preview.dataset, video._tuvimaStreamOffset);
    }
    if (preview.textContent !== text) preview.textContent = text;
}

export function attach(host, video) {
    if (!host || !video || states.has(host)) return;
    const state = { host, video, timer: null, holds: new Set(), controls: new Map(), hidden: false, touch: false, pressing: false, listeners: [], disposed: false };
    const listen = (target, name, handler, options) => {
        target.addEventListener(name, handler, options);
        state.listeners.push(() => target.removeEventListener(name, handler, options));
    };
    const controls = () => {
        for (const [element, original] of state.controls) {
            if (!host.contains(element)) { element.inert = original; state.controls.delete(element); }
        }
        for (const element of host.querySelectorAll('[data-playback-chrome]')) {
            if (!state.controls.has(element)) state.controls.set(element, element.inert);
        }
        return state.controls.keys();
    };
    // Browser diagnostics use only the request number and elapsed times. Never log stream URLs or cue text.
    let startedAt = null;
    let firstFrame = null;
    let firstCue = new WeakSet();
    const report = stage => {
        if (startedAt === null) return;
        console.debug('Video playback', {
            request: video.dataset.playbackRequestVersion, stage,
            elapsedMs: Math.round(performance.now() - startedAt),
            readyState: video.readyState, mediaError: video.error?.code, rejection: video.dataset.playbackStartFailure
        });
    };
    const cancelFrame = () => {
        if (firstFrame != null) video.cancelVideoFrameCallback?.(firstFrame);
        firstFrame = null;
    };
    state.listeners.push(cancelFrame);
    listen(video, 'loadstart', () => {
        cancelFrame();
        startedAt = performance.now();
        firstCue = new WeakSet();
        report('loadstart');
        firstFrame = video.requestVideoFrameCallback?.(() => {
            firstFrame = null;
            report('first frame');
        });
    });
    for (const event of ['loadedmetadata', 'canplay', 'playing', 'error']) {
        listen(video, event, () => report(event));
    }
    listen(video, 'load', event => {
        if (event.target?.tagName === 'TRACK') {
            firstCue.delete(event.target.track);
            report('track loaded');
        }
    }, true);
    const originals = new Map();
    const positionCues = () => {
        const rail = host.querySelector('[data-playback-seek-rail]');
        updatePreview(video);
        const frame = video.getBoundingClientRect();
        const picture = pictureBounds(frame, video.videoWidth, video.videoHeight);
        const railSteers = !state.hidden && railPositionsCues(rail, frame);
        const railTop = cueBoundary(picture, railSteers ? rail.getBoundingClientRect().top : null);
        const active = new Set();
        for (const track of Array.from(video.textTracks || [])) {
            if (track.mode !== 'showing') continue;
            for (const cue of Array.from(track.activeCues || [])) {
                if (!firstCue.has(track)) {
                    firstCue.add(track);
                    report('first active cue');
                }
                active.add(cue);
                if (!originals.has(cue)) originals.set(cue, { line:cue.line, snapToLines:cue.snapToLines, lineAlign:cue.lineAlign, position:cue.position, positionAlign:cue.positionAlign, size:cue.size, align:cue.align });
                const original = originals.get(cue);
                const authoredY = frame.top + frame.height * original.line / 100;
                const inside = !original.snapToLines && Number.isFinite(authoredY)
                    && authoredY >= picture.top + 12 && authoredY <= railTop - 12;
                if (!inside) {
                    // A cue that names no horizontal place of its own sits centered under the picture, whatever the cue box the browser built for it.
                    centerCue(cue, originals.get(cue));
                    if (originals.get(cue).lineAlign !== undefined) {
                        cue.snapToLines = false; cue.lineAlign = 'end'; cue.line = cueLine(railTop, frame);
                    } else {
                        // Chromium versions without native lineAlign ignore an expando assignment.
                        // Its native cue line box retains a 5%-of-frame font even with smaller ::cue text.
                        const font = typeof getComputedStyle === 'function' ? parseFloat(getComputedStyle(video).fontSize) : 18;
                        const lineHeight = Math.max((font || 18) * 1.3, frame.height * .05 * 1.3);
                        cue.snapToLines = false;
                        const columns = Math.max(1, frame.width * (cue.size || 100) / 100 / ((font || 18) * .6));
                        const rows = String(cue.text || '').replace(/<[^>]*>/g, '').split('\n')
                            .reduce((count, line) => count + Math.max(1, Math.ceil(line.length / columns)), 0);
                        cue.line = cueLine(railTop - rows * lineHeight, frame);
                    }
                }
                else Object.assign(cue, originals.get(cue));
            }
        }
        for (const [cue, original] of originals) {
            if (active.has(cue)) continue;
            Object.assign(cue, original);
            originals.delete(cue);
        }
    };
    const tracked = new Set();
    const bindTracks = () => { for (const track of Array.from(video.textTracks || [])) { if (!tracked.has(track)) { tracked.add(track); listen(track, 'cuechange', positionCues); } } positionCues(); };
    if (video.textTracks?.addEventListener) { listen(video.textTracks, 'addtrack', bindTracks); listen(video.textTracks, 'change', bindTracks); }
    state.restoreCues = () => { for (const [cue, original] of originals) Object.assign(cue, original); originals.clear(); };
    const hidden = value => {
        state.hidden = value;
        host.classList.toggle('playback-chrome-hidden', value);
        for (const element of controls()) element.inert = value || state.controls.get(element);
        positionCues();
    };
    // A mouse click or touch tap leaves focus on the pressed button, so only keyboard-visible focus holds the chrome open (D25: still fades after 3 s).
    const facts = () => ({
        panelOpen: state.holds.has('tool'),
        holds: [...state.holds].filter(reason => reason !== 'tool').length,
        pressing: state.pressing,
        paused: video.paused,
        ended: video.ended,
        loading: video.readyState < 2,
        error: !!video.error,
        controlsHovered: !state.touch && host.querySelector('[data-chrome-hold]:hover') !== null,
        controlFocused: host.querySelector('[data-playback-chrome] :focus-visible') !== null,
    });
    const held = () => chromeHeld(facts());
    const schedule = () => {
        clearTimeout(state.timer);
        if (held()) { hidden(false); return; }
        state.timer = setTimeout(() => { if (!held()) hidden(true); }, AUTO_HIDE_MS);
    };
    const reveal = () => { hidden(false); schedule(); };
    const onKey = event => {
        state.touch = false;
        if (event.target.closest?.('input,textarea,select,[contenteditable="true"],[role="combobox"],[role="listbox"]')) return;
        if (!host.contains(event.target) && document.fullscreenElement !== host
            && event.target !== document.body && event.target !== document.documentElement) return;
        reveal();
        if (event.key === 'Escape' && !event.defaultPrevented && document.fullscreenElement === host) {
            // The popover's capture listener consumes Escape before this bubble listener.
            document.exitFullscreen?.();
        }
    };
    const pointer = event => { state.touch = event.pointerType === 'touch'; reveal(); };
    listen(host, 'pointermove', pointer, { passive: true });
    // On touch every tap shows the controls and restarts the three second timer; they are never hidden by a tap.
    listen(host, 'pointerdown', event => {
        pointer(event);
        // A finger held on a slider or button keeps the controls open even if it stops moving.
        if (event.pointerType === 'touch' && event.target.closest?.('[data-playback-chrome]')) state.pressing = true;
    }, { passive: true });
    const release = () => { if (state.pressing) { state.pressing = false; schedule(); } };
    listen(document, 'pointerup', release, { passive: true });
    listen(document, 'pointercancel', release, { passive: true });
    listen(host, 'pointerenter', pointer, { passive: true });
    listen(host, 'pointerleave', schedule, { passive: true });
    listen(host, 'focusin', reveal);
    listen(host, 'focusout', () => queueMicrotask(schedule));
    listen(document, 'keydown', onKey);
    for (const name of ['play', 'playing', 'pause', 'ended', 'loadeddata', 'loadedmetadata', 'resize', 'canplay', 'error', 'emptied']) listen(video, name, reveal);
    listen(video, 'waiting', () => { state.holds.add('native-loading'); reveal(); });
    listen(video, 'stalled', () => { state.holds.add('native-loading'); reveal(); });
    listen(video, 'playing', () => { state.holds.delete('native-loading'); reveal(); });
    listen(video, 'canplay', () => { state.holds.delete('native-loading'); reveal(); });
    listen(video, 'seeked', bindTracks);
    listen(video, 'load', bindTracks, true);
    listen(video, 'error', bindTracks, true);
    listen(document, 'fullscreenchange', bindTracks);
    state.lastMediaTime = video.currentTime;
    listen(video, 'timeupdate', () => {
        // Managed tracks can finish loading after chrome and track inventory bind.
        // Refresh while visible even when that browser emits no cuechange for the load.
        bindTracks();
        const advancing = video.currentTime > state.lastMediaTime;
        state.lastMediaTime = video.currentTime;
        if (advancing && !video.paused && state.holds.delete('native-loading')) reveal();
    });
    const measure = () => {
        const bottom = host.querySelector('[data-playback-chrome-bottom]');
        const header = host.querySelector('[data-playback-chrome-header]');
        if (state.observedHeader !== header) {
            if (state.observedHeader) state.resizeObserver?.unobserve(state.observedHeader);
            if (header) state.resizeObserver?.observe(header);
            state.observedHeader = header;
        }
        if (state.observedBottom !== bottom) {
            if (state.observedBottom) state.resizeObserver?.unobserve(state.observedBottom);
            if (bottom) state.resizeObserver?.observe(bottom);
            state.observedBottom = bottom;
        }
        host.style.setProperty('--playback-chrome-height', `${bottom?.getBoundingClientRect().height || 0}px`);
        host.style.setProperty('--playback-chrome-header-height', `${header?.getBoundingClientRect().height || 0}px`);
        bindTracks();
    };
    state.resizeObserver = new ResizeObserver(measure);
    state.resizeObserver.observe(host);
    state.mutationObserver = new MutationObserver(() => { hidden(state.hidden); measure(); });
    state.mutationObserver.observe(host, { childList: true, subtree: true });
    state.reveal = reveal; state.schedule = schedule;
    states.set(host, state); measure(); reveal();
}

export function setHold(host, reason, active) {
    const state = states.get(host); if (!state) return;
    if (state.holds.has(reason) === active) return;
    if (active) state.holds.add(reason); else state.holds.delete(reason);
    state.reveal();
}

export function update(host, options = {}) {
    for (const [reason, active] of Object.entries(options)) setHold(host, reason, !!active);
}

export function reveal(host) { states.get(host)?.reveal(); }

export function detach(host) {
    const state = states.get(host); if (!state) return;
    clearTimeout(state.timer); state.restoreCues(); state.listeners.forEach(remove => remove());
    state.resizeObserver.disconnect(); state.mutationObserver.disconnect();
    for (const [element, originalInert] of state.controls) element.inert = originalInert;
    host.classList.remove('playback-chrome-hidden'); host.style.removeProperty('--playback-chrome-height');
    states.delete(host);
}
