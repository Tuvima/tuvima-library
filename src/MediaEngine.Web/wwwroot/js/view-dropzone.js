// The whole page is the drop target for files (spec view-section D9). A dashed outline shows while files are dragged over the window;
// dropped files go into the page's hidden file input, so the page handles them exactly like files picked with "Add media".
export function attach(overlay, input) {
    const hasFiles = (event) => Array.from(event.dataTransfer?.types ?? []).includes('Files');
    let depth = 0;
    const show = (on) => overlay.classList.toggle('is-active', on);
    const onEnter = (event) => { if (!hasFiles(event)) return; depth++; show(true); };
    const onOver = (event) => { if (!hasFiles(event)) return; event.preventDefault(); event.dataTransfer.dropEffect = overlay.dataset.busy ? 'none' : 'copy'; };
    const onLeave = (event) => { if (!hasFiles(event)) return; depth = Math.max(0, depth - 1); if (depth === 0) show(false); };
    const reset = () => { depth = 0; show(false); };
    const onDrop = (event) => {
        if (!hasFiles(event)) return;
        event.preventDefault();
        reset();
        if (overlay.dataset.busy || !input.isConnected || !event.dataTransfer.files.length) return;
        input.files = event.dataTransfer.files;
        input.dispatchEvent(new Event('change', { bubbles: true }));
    };
    window.addEventListener('blur', reset);
    window.addEventListener('dragend', reset);
    window.addEventListener('dragenter', onEnter);
    window.addEventListener('dragover', onOver);
    window.addEventListener('dragleave', onLeave);
    window.addEventListener('drop', onDrop);
    return {
        dispose() {
            reset();
            window.removeEventListener('blur', reset);
            window.removeEventListener('dragend', reset);
            window.removeEventListener('dragenter', onEnter);
            window.removeEventListener('dragover', onOver);
            window.removeEventListener('dragleave', onLeave);
            window.removeEventListener('drop', onDrop);
        },
    };
}

// Only a reminder lives in this tab. The Engine matches the reselected file by digest and owner.
const interrupted = 'view.transfer.interrupted';
export function needsReselection() {
    try { return sessionStorage.getItem(interrupted) === '1'; } catch { return false; }
}

export function forgetReminder() {
    try { sessionStorage.removeItem(interrupted); } catch {
        // Storage may be disabled.
    }
}

// Keep only File handles in this tab. Opening a stream remains lazy, including on retry.
export function retain(input) {
    const files = Array.from(input.files);
    input.value = '';
    let stop;
    return {
        open(index) { return files[index]; },
        slice(index, start, count) { return files[index].slice(start, start + count); },
        fingerprint(index) {
            stop?.();
            try { sessionStorage.setItem(interrupted, '1'); } catch {}
            return new Promise((resolve, reject) => {
                const worker = new Worker(new URL('./view-upload-worker.js', import.meta.url));
                const finish = digest => {
                    worker.terminate();
                    stop = null;
                    if (digest) resolve(digest);
                    else reject(new Error('Could not read the selected file.'));
                };
                stop = () => finish(null);
                worker.onerror = stop;
                worker.onmessage = ({ data }) => finish(data);
                worker.postMessage(files[index]);
            });
        },
        stop() { stop?.(); },
        forgetReminder,
        release(index) { files[index] = null; }
    };
}
