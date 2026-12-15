// Mounted only for the routed audio player or the expanded phone player.
class NowPlayingView extends HTMLElement {
    static observedAttributes = ['playing', 'subject', 'reveal'];

    connectedCallback() {
        this.root = this.parentElement;
        this.phone = this.root.hasAttribute('data-playback-full');
        this.events = new AbortController();
        const listen = (name, handler) =>
            document.addEventListener(name, handler, { capture: true, signal: this.events.signal });
        listen('click', event => {
            if (!this.waking || !event.detail) return;
            this.waking = false;
            event.preventDefault();
            event.stopImmediatePropagation();
        });
        listen('pointerdown', event => {
            this.waking = event.pointerType === 'touch' && this.root.contains(event.target)
                && this.root.hasAttribute('data-idle-player');
            this.keyboard = false;
            this.held = true;
            this.wake();
        });
        const release = () => {
            this.held = false;
            this.schedule();
        };
        listen('pointerup', release);
        listen('pointercancel', release);
        listen('pointermove', event => {
            if (event.pointerType === 'mouse') this.wake();
        });
        listen('keydown', () => {
            this.keyboard = true;
            this.wake();
        });
        listen('focusin', () => this.wake());
        listen('scroll', () => this.schedule());
        this.wake();
        this.revealChapter();
    }

    attributeChangedCallback(name) {
        if (!this.root) return;
        this.wake();
        if (name !== 'playing') this.revealChapter();
    }

    revealChapter() {
        cancelAnimationFrame(this.frame);
        if (!this.hasAttribute('reveal')) return;
        this.frame = requestAnimationFrame(() => {
            const row = this.root.querySelector('[data-playback-list-row="chapter"][aria-current="true"]');
            const list = row?.closest('[data-playback-list-scroll]');
            if (!list) return;
            const bounds = row.getBoundingClientRect();
            list.scrollTop += bounds.top - list.getBoundingClientRect().top
                - (list.clientHeight - bounds.height) / 2;
        });
    }

    wake() {
        this.root.removeAttribute('data-idle-player');
        this.dock?.removeAttribute('data-idle-dock');
        this.schedule();
    }

    schedule() {
        clearTimeout(this.timer);
        if (this.held || this.keyboard || this.getAttribute('playing') !== 'yes') return;
        this.timer = setTimeout(() => {
            const overlays = document.querySelectorAll('[role="dialog"], [role="menu"], [data-playback-panel-body]');
            if (Array.from(overlays).some(node => !node.contains(this.root) && node.getClientRects().length)
                || this.root.querySelector(':focus-visible')
                || (matchMedia('(hover: hover)').matches && this.root.querySelector('button:hover, input:hover'))) return;
            if (!this.phone) {
                this.dock = document.querySelector('.playback-app-frame__audio-dock');
                if (!this.dock || this.dock.matches(':hover') ||
                    this.dock.querySelector('[data-playback-full], :focus-visible')) return;
                this.dock.setAttribute('data-idle-dock', '');
            }
            this.root.setAttribute('data-idle-player', '');
        }, 5000);
    }

    disconnectedCallback() {
        this.events.abort();
        clearTimeout(this.timer);
        cancelAnimationFrame(this.frame);
        this.dock?.removeAttribute('data-idle-dock');
        this.root = null;
    }
}

customElements.define('now-playing-view', NowPlayingView);
