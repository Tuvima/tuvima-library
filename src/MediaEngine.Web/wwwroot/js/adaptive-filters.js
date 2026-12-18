// Measure the actual controls, including translated labels. Keep every selector mounted once.
class AdaptiveFilters extends HTMLElement {
    connectedCallback() {
        this.events = new AbortController();
        this.resize = new ResizeObserver(() => this.layout());
        this.childrenChanged = new MutationObserver(() => this.observeControls());
        this.childrenChanged.observe(this, { childList: true });
        this.observeControls();
        this.addEventListener('click', event => {
            if (!event.target.closest('.adaptive-filters__more button')) return;
            this.toggleAttribute('data-expanded');
            this.layout();
            if (this.hasAttribute('data-expanded')) {
                this.querySelector('[data-overflow] :is(button,select,input)')?.focus();
            }
        }, { signal: this.events.signal });
        this.addEventListener('keydown', event => {
            if (event.key !== 'Escape' || !this.hasAttribute('data-expanded') ||
                this.querySelector('[data-app-dismissible="open"]')) return;
            this.querySelector('.adaptive-filters__more button')?.focus();
            this.removeAttribute('data-expanded');
            this.layout();
        }, { signal: this.events.signal });
    }

    observeControls() {
        this.resize.disconnect();
        this.resize.observe(this);
        for (const child of this.children) this.resize.observe(child);
    }

    layout() {
        const more = this.querySelector(':scope > .adaptive-filters__more');
        const toggle = more?.querySelector('button');
        if (!toggle || !this.clientWidth) return;
        const controls = Array.from(this.children).filter(child => child !== more);
        const gap = parseFloat(getComputedStyle(this).columnGap) || 0;
        const widths = controls.map(child => child.getBoundingClientRect().width);
        const available = this.getBoundingClientRect().width;
        const over = widths.reduce((sum, width) => sum + width + gap, -gap) > available;
        let remaining = available - more.getBoundingClientRect().width;
        let first = controls.length;
        if (over) {
            first = widths.findIndex(width => (remaining -= width + gap) < 0);
        } else {
            if (toggle === document.activeElement) controls.at(-1)?.querySelector('button,select,input')?.focus();
            this.removeAttribute('data-expanded');
        }
        this.toggleAttribute('data-more', over);
        controls.forEach((child, index) => {
            if (index >= first && !child.hasAttribute('data-overflow') &&
                (child.contains(document.activeElement) || child.matches('[data-app-dismissible="open"]')))
                this.setAttribute('data-expanded', '');
            child.toggleAttribute('data-overflow', index >= first);
        });
        toggle.setAttribute('aria-expanded', String(this.hasAttribute('data-expanded')));
    }

    disconnectedCallback() {
        this.events.abort();
        this.resize.disconnect();
        this.childrenChanged.disconnect();
    }
}
customElements.define('tl-adaptive-filters', AdaptiveFilters);
