// Both readers own their gestures. The frame owns the visibility of their shared controls.
export function bindReaderChrome(shell) {
    const events = new AbortController();
    const options = { signal: events.signal };
    let timer;
    let paused = false;
    let hovering = false;

    function hide() {
        if (!paused && !hovering && !shell.querySelector(".rf-bar:focus-within, .rf-more[aria-expanded=true]")) {
            shell.dataset.chrome = "hidden";
        }
    }

    function show(hold = false) {
        clearTimeout(timer);
        shell.dataset.chrome = "shown";
        if (!paused && !hold) {
            timer = setTimeout(hide, 3000);
        }
    }

    function toggle() {
        if (paused) return;
        if (shell.dataset.chrome === "hidden") {
            show();
        } else {
            clearTimeout(timer);
            shell.dataset.chrome = "hidden";
        }
    }

    function revealAtEdge(event, frame) {
        if (event.pointerType !== "mouse" || event.buttons) return;
        const y = event.clientY + (frame?.getBoundingClientRect().top ?? 0);
        const bounds = shell.getBoundingClientRect();
        if (y - bounds.top < 90 || bounds.bottom - y < 90) show();
    }

    shell.addEventListener("pointermove", event => revealAtEdge(event), options);
    for (const bar of shell.querySelectorAll(".rf-bar")) {
        bar.addEventListener("pointerenter", event => {
            if (event.pointerType === "mouse") {
                hovering = true;
                show(true);
            }
        }, options);
        bar.addEventListener("pointerleave", event => {
            if (event.pointerType === "mouse") {
                hovering = false;
                show();
            }
        }, options);
        bar.addEventListener("focusin", () => show(true), options);
        bar.addEventListener("focusout", () => show(), options);
    }
    show();
    return {
        show,
        toggle,
        revealAtEdge,
        setPaused(value) {
            paused = value;
            show();
        },
        dispose() {
            events.abort();
            clearTimeout(timer);
            shell.dataset.chrome = "shown";
        },
    };
}
