let opener = null;
const states = new WeakMap();
const presentationObservers = new WeakMap();

export function initialize(root, stage, viewer) {
  opener = document.activeElement;
  root.focus({ preventScroll: true });
  const state = { scale: 1, x: 0, y: 0, dragging: false, px: 0, py: 0, pointers: new Map(), pinchDistance: 0, pinchScale: 1, swipe: null };
  states.set(stage, state);
  const photo = () => root.hasAttribute?.('data-photo');
  const send = action => {
    if (photo() && states.has(stage)) viewer?.invokeMethodAsync('PhotoGesture', action, state.scale);
  };
  const strip = () => root.querySelector('.photo-strip [aria-current="true"]');
  const center = () => {
    const active = strip();
    if (active) active.parentElement.scrollLeft = active.offsetLeft - (active.parentElement.clientWidth - active.offsetWidth) / 2;
  };
  // The strip is a moving window of already authorized items. Do not scroll the timeline behind it.
  if (viewer) {
    state.observer = new MutationObserver(() => {
      if (!root.querySelector('.media-viewer__info')) root.removeAttribute('data-expanded');
      if (!photo()) root.removeAttribute('data-clean');
      center();
    });
    state.observer.observe(root, { subtree: true, childList: true, attributes: true, attributeFilter: ['aria-current', 'data-photo'] });
    center();
    root.addEventListener('keydown', () => root.removeAttribute('data-clean'));
    state.resize = new ResizeObserver(center);
    state.resize.observe(root);
    let sheetStart;
    root.addEventListener('pointerdown', e => {
      const header = e.target.closest('.media-viewer__info header');
      sheetStart = null;
      if (photo() && header && !e.target.closest('button,a')) {
        header.setPointerCapture(e.pointerId);
        sheetStart = e.clientY;
      }
    });
    root.addEventListener('pointerup', e => {
      if (sheetStart != null && sheetStart - e.clientY > 50) root.setAttribute('data-expanded', '');
      if (sheetStart != null && e.clientY - sheetStart > 50) {
        if (root.hasAttribute('data-expanded')) root.removeAttribute('data-expanded');
        else send('dismiss');
      }
      sheetStart = null;
    });
  }
  const image = () => stage.querySelector('img');
  const render = () => { const target = image(); if (target) target.style.transform = `translate(${state.x}px,${state.y}px) scale(${state.scale})`; };
  stage.addEventListener('wheel', event => {
    if (!image()) return;
    event.preventDefault();
    state.scale = Math.max(1, Math.min(4, state.scale + (event.deltaY < 0 ? .2 : -.2)));
    if (state.scale === 1) state.x = state.y = 0;
    render();
    clearTimeout(state.wheel);
    state.wheel = setTimeout(() => send('zoom'), 80);
  }, { passive: false });
  const distance = () => { const points = [...state.pointers.values()]; return points.length < 2 ? 0 : Math.hypot(points[0].x - points[1].x, points[0].y - points[1].y); };
  stage.addEventListener('pointerdown', event => {
    if (!image()) return;
    state.tap = photo() && !state.pointers.size ? { x: event.clientX, y: event.clientY } : null;
    state.pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    stage.setPointerCapture(event.pointerId);
    if (state.pointers.size === 2) { state.pinchDistance = distance(); state.pinchScale = state.scale; state.dragging = false; state.swipe = null; }
    else if (state.scale > 1) { state.dragging = true; state.px = event.clientX; state.py = event.clientY; }
    else if (event.pointerType !== 'mouse') { state.swipe = { id: event.pointerId, x: event.clientX, y: event.clientY, time: event.timeStamp }; }
  });
  stage.addEventListener('pointermove', event => {
    if (!state.pointers.has(event.pointerId)) return;
    state.pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    if (state.pointers.size === 2 && state.pinchDistance > 0) {
      state.scale = Math.max(1, Math.min(4, state.pinchScale * distance() / state.pinchDistance));
      if (state.scale === 1) state.x = state.y = 0;
      render(); return;
    }
    if (!state.dragging) return;
    state.x += event.clientX - state.px; state.y += event.clientY - state.py; state.px = event.clientX; state.py = event.clientY; render();
  });
  // A quick horizontal flick on a fitted image goes to the next or previous photo through the viewer's own arrow buttons,
  // which exist only when there is somewhere to go. Zoomed images pan instead, and a pinch cancels the flick.
  const finishSwipe = event => {
    const swipe = state.swipe;
    state.swipe = null;
    if (!swipe || swipe.id !== event.pointerId || state.scale > 1) return;
    const dx = event.clientX - swipe.x, dy = event.clientY - swipe.y;
    if (photo() && Math.abs(dy) >= 60 && Math.abs(dy) > Math.abs(dx) * 1.5 && event.timeStamp - swipe.time < 700) {
      root.removeAttribute('data-clean');
      send(dy < 0 ? 'info' : 'dismiss');
      return;
    }
    if (Math.abs(dx) < 56 || Math.abs(dx) < Math.abs(dy) * 1.5 || event.timeStamp - swipe.time > 700) return;
    root.querySelector(dx < 0 ? '.media-viewer__navigate--next' : '.media-viewer__navigate--previous')?.click();
  };
  const release = event => { state.pointers.delete(event.pointerId); state.dragging = false; if (state.pointers.size < 2) state.pinchDistance = 0; };
  stage.addEventListener('pointerup', event => {
    if (photo() && state.pinchDistance) send('zoom');
    if (state.tap && photo() && Math.hypot(event.clientX - state.tap.x, event.clientY - state.tap.y) < 9) {
      if (state.single) {
        clearTimeout(state.single);
        state.single = null;
        setZoom(stage, state.scale > 1 ? 1 : 2);
        send('zoom');
      } else {
        state.single = setTimeout(() => {
          state.single = null;
          if (photo()) root.toggleAttribute('data-clean');
        }, 260);
      }
    }
    state.tap = null;
    finishSwipe(event);
    release(event);
  });
  stage.addEventListener('pointercancel', event => { state.tap = null; state.swipe = null; release(event); });
}
export function setZoom(stage, scale) { const state = states.get(stage); if (!state) return; state.scale = scale; if (scale === 1) state.x = state.y = 0; const image = stage.querySelector('img'); if (image) image.style.transform = `translate(${state.x}px,${state.y}px) scale(${scale})`; }
export function fit(stage) { setZoom(stage, 1); }
export function fullscreen(root) { if (!document.fullscreenElement) return root.requestFullscreen?.(); return document.exitFullscreen?.(); }
export async function toggleVideo(video) {
  if (!video) return false;
  if (!video.paused) {
    video.pause();
    return true;
  }
  try {
    await video.play();
    return true;
  } catch (error) {
    console.debug('Personal video playback was rejected.', error);
    return false;
  }
}
export function readVideoState(video) {
  const textTracks = Array.from(video?.textTracks || []).map((track, index) => ({
    Index: index, Label: track.label || track.language || `Subtitles ${index + 1}`,
    Language: track.language || '', Selected: track.mode === 'showing',
  }));
  const audioTracks = Array.from(video?.audioTracks || []).map((track, index) => ({
    Index: index, Label: track.label || track.language || `Audio ${index + 1}`,
    Language: track.language || '', Selected: !!track.enabled,
  }));
  return { Position: video?.currentTime || 0, Duration: Number.isFinite(video?.duration) ? video.duration : 0,
    Paused: video?.paused ?? true, Muted: video?.muted ?? false, Volume: video?.volume ?? 1,
    Speed: video?.playbackRate ?? 1, TextTracks: textTracks, AudioTracks: audioTracks };
}
export function selectVideoTextTrack(video, selectedIndex) {
  if (!video?.textTracks || selectedIndex >= video.textTracks.length) return false;
  for (let index = 0; index < video.textTracks.length; index++)
    video.textTracks[index].mode = index === selectedIndex ? 'showing' : 'disabled';
  return true;
}
export function selectVideoAudioTrack(video, selectedIndex) {
  if (!video?.audioTracks || video.audioTracks.length < 2 || selectedIndex < 0 || selectedIndex >= video.audioTracks.length) return false;
  for (let index = 0; index < video.audioTracks.length; index++)
    video.audioTracks[index].enabled = index === selectedIndex;
  return true;
}
export function seekVideo(video, position) { if (video) video.currentTime = Math.max(0, Math.min(Number.isFinite(video.duration) ? video.duration : position, position)); }
export function setVideoMuted(video, muted) { if (video) video.muted = !!muted; }
export function setVideoVolume(video, volume) { if (video) video.volume = Math.max(0, Math.min(1, volume)); }
export function setVideoSpeed(video, speed) { if (video) video.playbackRate = Math.max(.5, Math.min(3, speed)); }
export function canVideoPiP(video) { return !!video && !!document.pictureInPictureEnabled && typeof video.requestPictureInPicture === 'function'; }
export function canVideoFullscreen(root) { return !!root && !!document.fullscreenEnabled && typeof root.requestFullscreen === 'function'; }
export async function toggleVideoPiP(video) {
  if (!canVideoPiP(video)) return false;
  try {
    if (document.pictureInPictureElement) { await document.exitPictureInPicture(); return false; }
    await video.requestPictureInPicture();
    return true;
  } catch (error) {
    console.debug('Personal video picture in picture was rejected.', error);
    return false;
  }
}
export async function releaseVideo(video) {
  if (!video) return;
  try {
    if (document.pictureInPictureElement === video)
      await document.exitPictureInPicture();
  } catch (error) {
    console.debug('Personal video picture in picture could not be closed.', error);
  }
  video.pause();
}
export function pauseMedia(media) { media?.pause?.(); }
export function getMediaPresentation(media, root) {
  if (document.pictureInPictureElement === media) return 'PictureInPicture';
  if (document.fullscreenElement === root) return 'Fullscreen';
  return 'PrimaryVideo';
}
export function observeVideoPresentation(video, root, dotNetReference) {
  stopObservingVideoPresentation(video);
  if (!video || !root || !dotNetReference) return;
  const notify = () => dotNetReference.invokeMethodAsync('HandleVideoPresentationChanged').catch(() => {});
  const onFullscreenChange = () => notify();
  video.addEventListener('enterpictureinpicture', notify);
  video.addEventListener('leavepictureinpicture', notify);
  document.addEventListener('fullscreenchange', onFullscreenChange);
  presentationObservers.set(video, { notify, onFullscreenChange });
}
export function stopObservingVideoPresentation(video) {
  const observer = presentationObservers.get(video);
  if (!observer || !video) return;
  video.removeEventListener('enterpictureinpicture', observer.notify);
  video.removeEventListener('leavepictureinpicture', observer.notify);
  document.removeEventListener('fullscreenchange', observer.onFullscreenChange);
  presentationObservers.delete(video);
}
export function isEditableFocus() { return !!document.activeElement?.closest?.('input, textarea, select, [contenteditable="true"]'); }
export function restoreFocus() { opener?.focus?.({ preventScroll: true }); opener = null; }
export function dispose(stage) {
  const state = states.get(stage);
  clearTimeout(state?.single);
  clearTimeout(state?.wheel);
  state?.observer?.disconnect();
  state?.resize?.disconnect();
  states.delete(stage);
}
