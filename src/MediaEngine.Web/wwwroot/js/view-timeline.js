import { observe as layoutGrid } from './justified-gallery.js';
import { activeTimelineSection, scrollToTimelineSection } from './timeline-scroll.js';
const observers = new WeakMap();

// Short desktop layouts move scrolling from the content pane to the shell.
// Resolve the bounded owner each time the viewport changes, rather than using
// the content's growing height to size its own sticky date navigator.
export function resolveTimelineScrollRoot(anchor) {
  for (let element=anchor?.parentElement; element; element=element.parentElement) {
    if (['auto','scroll'].includes(getComputedStyle(element).overflowY)) return element;
  }
  return null;
}

export function timelineRailHeight(rootRect, railTop, viewportHeight) {
  const bottom=Math.min(viewportHeight,rootRect.bottom);
  const top=Math.max(0,rootRect.top)+20;
  return Math.max(120,bottom-Math.max(top,Math.min(railTop,bottom-140))-20);
}

const positions = new WeakMap();

export function rememberPosition(anchor) {
  const root = resolveTimelineScrollRoot(anchor);
  if (!root) return;
  const top = root.getBoundingClientRect().top;
  for (const tile of anchor.parentElement.querySelectorAll('[data-timeline-id]')) {
    const rect = tile.getBoundingClientRect();
    if (rect.bottom <= top + (tile.closest?.('.view-immersive') ? 46 : 0)) continue;
    positions.set(anchor, { id: tile.dataset.timelineId, offset: rect.top - top });
    return tile.dataset.timelineId;
  }
}

export function restorePosition(anchor) {
  const saved = positions.get(anchor);
  positions.delete(anchor);
  if (!saved) return;
  const root = resolveTimelineScrollRoot(anchor);
  const tile = anchor.parentElement?.querySelector(`[data-timeline-id="${saved.id}"]`);
  if (!root || !tile) return;
  // Blazor may call this before the child layouts' own after-render callbacks.
  // Resolve the new row heights before measuring the anchor.
  if (tile.closest?.('.view-immersive')) {
    for (const observer of anchor.parentElement.querySelectorAll('[data-gallery-observer]')) layoutGrid(observer);
  }
  const rect = tile.getBoundingClientRect();
  const offset = rect.height ? Math.max(saved.offset, Math.min(46, 70 - rect.height)) : saved.offset;
  root.scrollTop += rect.top - root.getBoundingClientRect().top - offset;
}

export function observeTimeline(anchor, dotnet, canLoadMore = false, canLoadNewer = false) {
  disconnectTimeline(anchor);
  if (!anchor?.isConnected) return;

  let root = resolveTimelineScrollRoot(anchor);
  const timeline = anchor.parentElement?.querySelector('.view-timeline');
  if (!root || !timeline) return;

  let loadObserver = null;
  const bindLoadObserver = () => {
    loadObserver?.disconnect(); loadObserver=null;
    if (!canLoadMore) return;
    loadObserver = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) dotnet.invokeMethodAsync('LoadMoreFromObserverAsync');
    }, { root, rootMargin:'700px 0px' });
    loadObserver.observe(anchor);
    if (observers.has(anchor)) observers.get(anchor).loadObserver=loadObserver;
  };
  bindLoadObserver();

  // Only seek backwards on an upward gesture. A month jump initially shows the top edge too.
  let previousTop = root.scrollTop;
  let seeking = false;
  const seekNewer = () => {
    if (!canLoadNewer || seeking || timeline.getBoundingClientRect().top < root.getBoundingClientRect().top - 600) return;
    seeking = true;
    dotnet.invokeMethodAsync('LoadNewerFromObserverAsync').finally(() => { seeking = false; });
  };
  const controls = bindPhotoControls(timeline, dotnet);
  const wheel = event => { if (event.deltaY < 0 && root.scrollTop === 0 && timeline.contains(event.target)) seekNewer(); };
  timeline.addEventListener('wheel', wheel, {passive:true});
  let frame = 0;
  let lastPeriod = '';
  const updateActivePeriod = () => {
    frame = 0;
    const currentRoot=resolveTimelineScrollRoot(anchor);
    if (currentRoot && currentRoot!==root) {
      root.removeEventListener('scroll',scheduleUpdate); resizeObserver.unobserve(root);
      root=currentRoot; root.addEventListener('scroll',scheduleUpdate,{passive:true}); resizeObserver.observe(root);
      if (observers.has(anchor)) observers.get(anchor).root=root;
      bindLoadObserver(); lastPeriod='';
    }
    if (root.scrollTop < previousTop) seekNewer();
    previousTop = root.scrollTop;
    const sections = [...timeline.querySelectorAll('.view-month[data-year][data-month]')];
    if (!sections.length) return;

    const rootRect = root.getBoundingClientRect();
    controls.update(rootRect);
    const rail = root.querySelector('.photo-scrubber') ?? root.querySelector('.view-timeline-scrubber');
    if (rail) {
      const availableHeight=timelineRailHeight(rootRect,rail.getBoundingClientRect().top,innerHeight);
      rail.style.setProperty('--timeline-rail-height', `${availableHeight}px`);
    }
    const current = activeTimelineSection(sections, root, innerHeight);

    const period = `${current.dataset.year}-${current.dataset.month}`;
    if (period === lastPeriod) return;
    lastPeriod = period;
    dotnet.invokeMethodAsync(
      'SetActiveTimelinePeriod',
      Number(current.dataset.year),
      Number(current.dataset.month)).then(() => requestAnimationFrame(() => {
        if (!anchor.isConnected || !rail || !matchMedia('(min-width:901px)').matches) return;
        if (lastPeriod !== period || rail.matches(':hover, :focus-within')) return;
        const active = rail.querySelector('.view-timeline-scrubber__months button.is-active')
          ?? rail.querySelector('.view-timeline-scrubber__year.is-active > button');
        if (!active) return;
        const bounds = rail.getBoundingClientRect();
        const item = active.getBoundingClientRect();
        if (item.bottom > bounds.bottom) rail.scrollTop += item.bottom - bounds.bottom;
        else if (item.top < bounds.top) rail.scrollTop -= bounds.top - item.top;
      })).catch(() => { /* The owning Blazor circuit may have disconnected. */ });
  };

  const scheduleUpdate = () => {
    if (frame) return;
    frame = requestAnimationFrame(updateActivePeriod);
  };

  root.addEventListener('scroll', scheduleUpdate, { passive: true });
  window.addEventListener('resize',scheduleUpdate,{passive:true});
  const resizeObserver = new ResizeObserver(scheduleUpdate);
  resizeObserver.observe(timeline);
  resizeObserver.observe(root);
  updateActivePeriod();

  observers.set(anchor, {
    loadObserver,
    resizeObserver,
    root,
    scheduleUpdate,
    cancelFrame: () => {
      controls.dispose();
      timeline.removeEventListener('wheel', wheel);
      if (frame) cancelAnimationFrame(frame);
    }
  });
}

export function jumpToPeriod(year, month) {
  const section = document.querySelector(`.view-month[data-year="${year}"][data-month="${month}"]`);
  if (!section) return false;
  const scroller = resolveTimelineScrollRoot(section);
  if (!scroller) return false;
  const sections = [...scroller.querySelectorAll('.view-month[data-year][data-month]')];
  scrollToTimelineSection(section, sections, scroller, innerHeight, matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth');
  return true;
}

export function disconnectTimeline(anchor) {
  const value = observers.get(anchor);
  if (!value) return;
  value.loadObserver?.disconnect();
  value.resizeObserver?.disconnect();
  value.root.removeEventListener('scroll', value.scheduleUpdate);
  window.removeEventListener('resize',value.scheduleUpdate);
  value.cancelFrame();
  observers.delete(anchor);
}

export function focusFirstPeriod() {
  const heading = document.querySelector('.view-timeline .view-month > h2');
  if (!heading) return;
  heading.scrollIntoView({
    block: 'start',
    behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth'
  });
  heading.focus({ preventScroll: true });
}

// Select mode "Download": hands each original to the browser one after another. The grants are same-origin links, so
// the download attribute makes them save instead of opening; the short gap keeps browsers from collapsing the burst.
export async function downloadFiles(files) {
  for (const file of files ?? []) {
    if (!file?.url) continue;
    const anchor = document.createElement('a');
    anchor.href = file.url;
    anchor.download = file.name || '';
    anchor.rel = 'noopener';
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    await new Promise(resolve => setTimeout(resolve, 300));
  }
}

// Use the server's complete month index for distant jumps, with day stops
// inside a loaded month. Moving the thumb never fetches another window.
export function photoStops(months, days) {
  const result = new Map();
  for (const month of months) result.set(month, { key: month });
  for (const day of days) {
    const key = day.id.slice(5);
    result.set(key, { key, day });
    if (key.endsWith('-01')) result.delete(key.slice(0, 7));
  }
  return [...result.values()].sort((a, b) => b.key.localeCompare(a.key));
}

function bindPhotoControls(timeline, dotnet) {
  const listeners = new AbortController();
  const signal = listeners.signal;
  const rail = timeline.parentElement.querySelector('.photo-scrubber');
  const track = rail?.querySelector('.photo-track');
  const select = rail?.querySelector('select');
  const marker = track?.querySelector('.photo-marker');
  const days = [...timeline.querySelectorAll('.view-date-group h3')];
  const pad = n => String(n).padStart(2, '0');
  const months = [...(select?.options ?? [])].filter(o => o.value.includes('/')).map(o => {
    const [year, month] = o.value.split('/');
    return year + '-' + pad(month);
  });
  const stops = photoStops(months, days);
  const labels = document.createElement('div');
  labels.setAttribute('aria-hidden', 'true');
  labels.className = 'photo-ticks';
  track?.prepend(labels);
  let labelHeight = -1;
  function markDates() {
    const height = track.clientHeight;
    if (labelHeight === height) return;
    labelHeight = height;
    const stride = Math.max(1, Math.ceil((stops.length - 1) * 48 / Math.max(1, height)));
    labels.replaceChildren();
    for (let i = 0; i < stops.length; i += stride) {
      const tick = document.createElement('span');
      const [year, month, day] = stops[i].key.split('-').map(Number);
      tick.textContent = day || new Date(year, month - 1).toLocaleString(undefined, { month:'short' });
      tick.style.top = (100 * i / Math.max(1, stops.length - 1)) + '%';
      labels.append(tick);
    }
  }
  const dateFormat = new Intl.DateTimeFormat(undefined, { year:'numeric', month:'short' });
  let active = -1, preview = null;
  function show(index) {
    const { key, day } = stops[index];
    const [year, month, date] = key.split('-').map(Number);
    const label = dateFormat.format(new Date(year, month - 1, 1));
    const text = day ? day.textContent.trim() + ' ' + year : label;
    marker.textContent = preview !== null ? text : (date || label.split(' ')[0]);
    rail.querySelector('.photo-periods').dataset.period = label.replace(' ', '\n');
    marker.style.setProperty('--position', (index * 100 / Math.max(1, stops.length - 1)) + '%');
    track.setAttribute('aria-valuemin', '0');
    track.setAttribute('aria-valuemax', stops.length - 1);
    track.setAttribute('aria-valuenow', index);
    track.setAttribute('aria-valuetext', text);
  }
  function jump(index) {
    const { key, day } = stops[index];
    if (day) {
      day.closest('.view-date-group').scrollIntoView({ block:'start' });
    } else if (select) {
      const [year, month] = key.split('-');
      select.value = year + '/' + Number(month);
      select.dispatchEvent(new Event('change', { bubbles:true }));
    }
  }
  function move(event) {
    const rect = track.getBoundingClientRect();
    const fraction = Math.max(0, Math.min(1, (event.clientY - rect.top) / rect.height));
    preview = Math.round(fraction * (stops.length - 1));
    show(preview);
  }
  if (track && stops.length) {
    track.addEventListener('pointerdown', e => {
      if (!e.isPrimary || e.button !== 0) return;
      track.setPointerCapture(e.pointerId);
      track.classList.add('is-dragging');
      move(e);
    }, { signal });
    track.addEventListener('pointermove', e => {
      if (track.hasPointerCapture(e.pointerId)) move(e);
    }, { signal });
    track.addEventListener('pointerup', e => {
      if (track.hasPointerCapture(e.pointerId) && preview !== null) jump(preview);
    }, { signal });
    track.addEventListener('lostpointercapture', () => {
      preview = null;
      track.classList.remove('is-dragging');
      if (active >= 0) show(active);
    }, { signal });
    track.addEventListener('keydown', e => {
      const next = { ArrowUp:active-1, ArrowDown:active+1, Home:0, End:stops.length-1 }[e.key];
      if (next === undefined) return;
      e.preventDefault();
      jump(Math.max(0, Math.min(stops.length - 1, next)));
    }, { signal });
  }
  let distance = 0;
  const span = ([a,b]) => Math.hypot(a.clientX-b.clientX, a.clientY-b.clientY);
  timeline.addEventListener('touchstart', e => {
    distance = e.touches.length === 2 ? span(e.touches) : 0;
  }, { signal, passive:true });
  timeline.addEventListener('touchmove', e => {
    if (!distance || e.touches.length !== 2) return;
    if (e.cancelable) e.preventDefault();
    const delta = span(e.touches) - distance;
    if (Math.abs(delta) < 42) return;
    distance = span(e.touches);
    dotnet.invokeMethodAsync('PinchTimeline', Math.sign(delta)).catch(() => {});
  }, { signal, passive:false });
  return {
    update(bounds) {
      if (!track || !stops.length || preview !== null) return;
      markDates();
      const index = stops.findIndex(s => s.day?.closest('.view-date-group').getBoundingClientRect().bottom > bounds.top + 46);
      const last = stops.findLastIndex(s => s.day);
      const atEnd = timeline.getBoundingClientRect().bottom <= bounds.bottom + 1 &&
        timeline.getBoundingClientRect().top < bounds.top - 1;
      const next = atEnd && last >= 0 ? last : index < 0 ? stops.length - 1 : index;
      if (next !== active) show(active = next);
    },
    dispose() { listeners.abort(); labels.remove(); }
  };
}

export function readTileSize(profile) {
  try {
    const raw = localStorage.getItem('view.photo-size.' + profile);
    return ['0','1','2'].includes(raw) ? Number(raw) : null;
  } catch { return null; } // Restricted storage falls back to the profile setting.
}

export function saveTileSize(profile, size) {
  try { localStorage.setItem('view.photo-size.' + profile, String(size)); }
  catch { /* The server preference is already saved. */ }
}
