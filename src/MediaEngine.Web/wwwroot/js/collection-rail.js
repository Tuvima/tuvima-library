// Both responsive copies share a preference, but only the visible one may save a scroll anchor.
class CollectionRail extends HTMLElement {
    connectedCallback() {
        this.frame = requestAnimationFrame(() => this.attachRail());
    }

    attachRail() {
        const rows = this.querySelector('.collection-rail__rows');
        const toggle = this.querySelector('.collection-rail__toggle');
        // Streaming SSR may connect the custom element before its contents arrive.
        if (!rows || !toggle) {
            this.pending ??= new MutationObserver(() => this.attachRail());
            this.pending.observe(this, { childList: true, subtree: true });
            return;
        }
        this.pending?.disconnect();
        const key = 'collection-rail:' + this.dataset.key;
        const read = (store, suffix) => {
            try { return window[store].getItem(key + suffix); } catch { return null; }
        };
        const save = (store, suffix, value) => {
            try { window[store].setItem(key + suffix, value); } catch { /* Private browsing */ }
        };
        const restore = () => {
            if (!rows.clientHeight) return;
            const anchor = read('sessionStorage', ':anchor');
            const link = Array.from(rows.querySelectorAll('a[href]')).find(a => a.getAttribute('href') === anchor);
            const top = rows.getBoundingClientRect().top;
            if (link) rows.scrollTop += link.getBoundingClientRect().top - top;
            reveal();
        };
        const reveal = () => {
            const active = rows.querySelector('a[aria-current="page"]');
            if (!active || !rows.clientHeight) return;
            const box = rows.getBoundingClientRect();
            const item = active.getBoundingClientRect();
            if (item.top < box.top) rows.scrollTop += item.top - box.top;
            else if (item.bottom > box.bottom) rows.scrollTop += item.bottom - box.bottom;
        };
        const sync = () => {
            rows.hidden = read('localStorage', ':collapsed') === 'true';
            toggle.setAttribute('aria-expanded', String(!rows.hidden));
        };
        sync();
        this.events = new AbortController();
        const options = { signal: this.events.signal };
        toggle.addEventListener('click', () => {
            const collapsed = !rows.hidden;
            save('localStorage', ':collapsed', String(collapsed));
            for (const rail of document.querySelectorAll('tl-collection-rail')) {
                if (rail.dataset.key !== this.dataset.key) continue;
                const list = rail.querySelector('.collection-rail__rows');
                if (!list) continue;
                list.hidden = collapsed;
                rail.querySelector('.collection-rail__toggle').setAttribute('aria-expanded', String(!collapsed));
            }
        }, options);
        rows.addEventListener('scroll', () => {
            if (!rows.clientHeight || this.scrollFrame) return;
            this.scrollFrame = requestAnimationFrame(() => {
                this.scrollFrame = 0;
                if (!rows.clientHeight) return;
                const top = rows.getBoundingClientRect().top;
                for (const a of rows.querySelectorAll('a[href]')) {
                    if (a.getBoundingClientRect().bottom > top) {
                        save('sessionStorage', ':anchor', a.getAttribute('href'));
                        break;
                    }
                }
            });
        }, options);
        this.size = new ResizeObserver(restore);
        this.size.observe(rows);
        this.changes = new MutationObserver(records => {
            if (records.some(record => record.type === 'childList')) restore();
            else reveal();
        });
        this.changes.observe(rows, { subtree: true, childList: true, attributeFilter: ['aria-current'] });
    }

    disconnectedCallback() {
        cancelAnimationFrame(this.frame);
        cancelAnimationFrame(this.scrollFrame);
        this.scrollFrame = 0;
        this.pending?.disconnect();
        this.events?.abort();
        this.size?.disconnect();
        this.changes?.disconnect();
    }
}
customElements.define('tl-collection-rail', CollectionRail);
