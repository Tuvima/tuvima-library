import { widthFromDelta } from './column-width.js';

export function attach(root, receiver) {
    const events = new AbortController();
    const on = (type, fn) => root.addEventListener(type, fn, { signal: events.signal });
    let drag;
    let rows;
    const fit = () => {
        if (!rows) return;
        let available = rows.clientWidth - 300;
        const tracks = ['minmax(0,1fr)'];
        for (const pair of rows.dataset.widths.split(',')) {
            const [key, value] = pair.split(':');
            const width = key === drag?.key ? drag.value : Number(value);
            if (key === 'preview') {
                root.style.setProperty('--doc-preview', width + 'px');
                continue;
            }
            const hidden = width > available && key !== drag?.key;
            rows.querySelectorAll('[data-field="' + CSS.escape(key) + '"]').forEach(cell => cell.hidden = hidden);
            if (hidden) continue;
            available -= width;
            tracks.push(width + 'px');
        }
        rows.style.setProperty('--doc-tracks', tracks.join(' '));
    };
    const size = new ResizeObserver(fit);
    function connect() {
        const next = root.querySelector('.document-rows');
        if (next !== rows) {
            size.disconnect();
            rows = next;
            if (rows) size.observe(rows);
        }
        fit();
    }
    const changes = new MutationObserver(connect);
    changes.observe(root, {childList:true, subtree:true, attributes:true, attributeFilter:['data-widths']});
    connect();
    function start(e) {
        const target = e.target.closest('[data-width-key]');
        if (!target || (e.type === 'pointerdown' && e.button !== 0)) return;
        const key = target.dataset.widthKey;
        const width = Number(target.getAttribute('aria-valuenow'));
        return { target, key, width, value: width, x: e.clientX, id: e.pointerId,
            min: Number(target.getAttribute('aria-valuemin')), max: Number(target.getAttribute('aria-valuemax')) };
    }
    function resize(d, delta) {
        d.value = widthFromDelta(d.width, d.key === 'preview' ? -delta : delta, d.min, d.max);
        if (drag) fit();
        d.target.setAttribute('aria-valuenow', d.value);
    }
    function save(d) {
        receiver.invokeMethodAsync('SaveWidth', d.key, d.value).catch(() => resize(d, 0));
    }
    on('pointerdown', e => {
        if (drag) return;
        drag = start(e);
        if (!drag) return;
        drag.target.setPointerCapture(e.pointerId);
        e.preventDefault();
    });
    on('pointermove', e => { if (drag?.id === e.pointerId) resize(drag, e.clientX - drag.x); });
    on('pointerup', e => { if (drag?.id === e.pointerId) { save(drag); drag = null; } });
    on('lostpointercapture', e => { if (drag?.id === e.pointerId) { resize(drag, 0); drag = null; } });
    on('keydown', e => {
        if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
        const d = start(e);
        if (!d) return;
        e.preventDefault();
        resize(d, e.key === 'ArrowLeft' ? -8 : 8);
        save(d);
    });
    return { dispose() { events.abort(); size.disconnect(); changes.disconnect(); } };
}

export function restore(root, id, index) {
    const rows = root.querySelectorAll('[data-document-id]');
    const row = Array.from(rows).find(r => r.dataset.documentId === id) ?? rows[Math.min(index, rows.length - 1)];
    if (!row) return;
    row.querySelector('button')?.focus({ preventScroll: true });
    const rect = row.getBoundingClientRect();
    if (rect.top < 80 || rect.bottom > innerHeight) row.scrollIntoView({block:'center', behavior:'instant'});
}

export function layout(key, value) {
    try {
        if (value === null) localStorage.removeItem(key);
        else if (value) localStorage.setItem(key, JSON.stringify(value));
        else return JSON.parse(localStorage.getItem(key));
    } catch { /* Storage can be unavailable on a private browser. */ }
    return null;
}
