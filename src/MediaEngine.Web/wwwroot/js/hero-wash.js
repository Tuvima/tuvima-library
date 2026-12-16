// Estimate the atmosphere from the rendered image, including neutral areas.
// Trim each channel's tails so small logos and bright highlights have little influence.
export function sampleWash(pixels) {
    const channels = [[], [], []];
    for (let i = 0; i < pixels.length; i += 4) {
        if (pixels[i + 3] < 128) continue;
        for (let c = 0; c < 3; c++) channels[c].push(pixels[i + c]);
    }
    const count = channels[0].length;
    if (!count) return null;
    const trim = Math.floor(count * .1);
    const rgb = channels.map(values => values.sort((a, b) => a - b)
        .slice(trim, count - trim).reduce((a, b) => a + b, 0) / (count - 2 * trim));
    // Keep a recognizable hue on large fields of color, with a dark text surface.
    const gray = rgb[0] * .213 + rgb[1] * .715 + rgb[2] * .072;
    const scale = Math.min(1, 72 / Math.max(gray, 1));
    return rgb.map(v => Math.round((gray + (v - gray) * .55) * scale));
}

// Match the transparent title silhouette to contrast in the local rendition.
// Comparing the mark with its immediate surround tolerates different ink colours.
export function embeddedTitle(pixels, w, h, alpha, lw, lh) {
    let left = lw, right = -1, top = lh, bottom = -1;
    for (let y = 0; y < lh; y++) for (let x = 0; x < lw; x++) {
        if (alpha[y*lw+x] <= 28) continue;
        left = Math.min(left,x); right = Math.max(right,x);
        top = Math.min(top,y); bottom = Math.max(bottom,y);
    }
    if (right <= left || bottom <= top) return null;
    const edges = Float32Array.from(pixels, (v,i) =>
        i%w < 2 || i%w >= w-2 ? 0 : v - (pixels[i-2]+pixels[i+2])/2);
    let best = null;
    for (let width = Math.round(.14*w); width < .97*w; width++) {
        const height = Math.round(width*(bottom-top+1)/(right-left+1));
        if (height > h) break;
        if (height < 6) continue;
        const mask = new Float32Array(width*height);
        const shape = new Float32Array(mask.length);
        const sx = (right-left+1)/width, sy = (bottom-top+1)/height;
        for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) {
            const a = (top+Math.floor((y+.25)*sy))*lw+left;
            const b = (top+Math.floor((y+.75)*sy))*lw+left;
            const l = Math.floor((x+.25)*sx), r = Math.floor((x+.75)*sx);
            mask[y*width+x] = (alpha[a+l]+alpha[a+r]+alpha[b+l]+alpha[b+r])/4;
        }
        let norm = 0;
        const pairs = [];
        for (let k = 0; k < mask.length; k++) {
            if (k%width < 2 || k%width >= width-2) continue;
            shape[k] = mask[k]-(mask[k-2]+mask[k+2])/2;
            norm += shape[k]**2;
        }
        // A cheap edge vote rejects unrelated patches before full correlation.
        for (let y = 2; y < height-2; y++) for (let x = 4; x < width-4; x++) {
            for (const step of [2,width*2]) {
                const k = y*width+x, delta = shape[k+step]-shape[k-step];
                if (Math.abs(delta) < 100) continue;
                const offset = Math.sign(delta)*(step === 2 ? 2 : w*2);
                pairs.push(y*w+x+offset,y*w+x-offset);
            }
        }
        if (pairs.length < 50) continue;
        const sample = new Int32Array(96);
        for (let k = 0; k < 48; k++) {
            const j = Math.floor(k*pairs.length/96)*2;
            sample[2*k] = pairs[j]; sample[2*k+1] = pairs[j+1];
        }
        for (let y = 0; y <= h-height; y++) for (let x = 0; x <= w-width; x++) {
            let vote = 0;
            const start = y*w+x;
            for (let k = 0; k < 96; k+=2) {
                const diff = edges[start+sample[k]] - edges[start+sample[k+1]];
                if (diff > 6) vote++;
                if (diff < -6) vote--;
                if (k === 30 && Math.abs(vote) < 6) break;
            }
            if (Math.abs(vote) < 19) continue;
            let cross = 0, energy = 0;
            for (let row = 0; row < height; row++) for (let col = 2; col < width-2; col++) {
                const v = edges[start+row*w+col];
                cross += shape[row*width+col]*v; energy += v*v;
            }
            // Tiny silhouettes can line up with incidental edges. Require stronger
            // correlation there, and allow more background noise across large marks.
            const area = width * height;
            const weight = width >= .22*w && area >= 720 ? Math.max(1, Math.sqrt(area/1100)) : Math.sqrt(area/1100);
            const score = Math.abs(cross) / Math.sqrt(norm*energy || 1) * Math.min(1.2, weight);
            if (!best || score > best.score) best = { score, x:x/w, y:y/h, width:width/w, height:height/h };
        }
    }
    return best;
}

// Alternate artwork often translates the title or stacks its words. Look for a
// prominent line of glyphs independently of the downloaded logo. Coordinates
// are measured on a 480px-wide sample; the result is in source fractions.
export function titleLettering(rgba, width = 480) {
    const size = rgba.length / 4;
    const height = size / width;
    if (!Number.isInteger(height) || height < 24 || height > width * 2) return null;
    const gray = new Uint8Array(size);
    const labels = new Uint8Array(size);
    const queue = new Int32Array(size);
    for (let i = 0; i < size; i++) {
        gray[i] = (rgba[4*i] + 2*rgba[4*i+1] + rgba[4*i+2]) >> 2;
    }

    let best = null;
    for (const cut of [65, 80, 105, 145, 185, 220]) {
        // Label connected regions of either polarity. Zero marks visited pixels.
        const parts = [];
        for (let i = 0; i < size; i++) labels[i] = gray[i] >= cut ? 1 : 2;
        for (let i = 0; i < size; i++) {
            const ink = labels[i];
            if (!ink) continue;
            let left = i % width, right = left, top = Math.floor(i / width), bottom = top;
            let count = 1;
            queue[0] = i;
            labels[i] = 0;
            for (let j = 0; j < count; j++) {
                const k = queue[j], x = k % width, y = Math.floor(k / width);
                left = Math.min(left, x);
                right = Math.max(right, x);
                bottom = Math.max(bottom, y);
                if (x && labels[k-1] === ink) visit(k-1);
                if (x < width-1 && labels[k+1] === ink) visit(k+1);
                if (labels[k-width] === ink) visit(k-width);
                if (labels[k+width] === ink) visit(k+width);
            }
            function visit(index) {
                labels[index] = 0;
                queue[count++] = index;
            }
            const w = right-left+1, h = bottom-top+1;
            if (h < 10 || h > height*.39 || w < 2 || w > h*2.4 || w < h*.07 ||
                count < 12 || count < .09*w*h || !top || !left || right === width-1 || bottom === height-1) continue;

            // Measure boundary contrast once per component, even if several
            // candidate baselines cross it. Include narrow counters in the letters.
            let delta = 0, edges = 0;
            for (let y = top; y <= bottom; y++) for (let x = left; x <= right; x++) {
                const k = y*width+x;
                if ((gray[k] >= cut) !== (ink === 1)) continue;
                for (const v of [k-1, k+1, k-width, k+width]) {
                    if ((gray[v] >= cut) === (ink === 1)) continue;
                    delta += Math.abs(gray[k]-gray[v]);
                    edges++;
                }
            }
            parts.push({left, right, top, bottom, h, ink, delta, edges, solid: count > .88*w*h});
        }

        // Score runs with a common cap height and baseline, including a slight
        // tilt. Tiny captions, solid rectangles and irregular textures lose weight.
        if (parts.length > 500) continue;
        parts.sort((a,b) => a.left-b.left);
        for (const first of parts) for (const slope of [0, .15, -.15]) {
            let last = first, top = first.top, bottom = first.bottom;
            let count = 1, boxes = Number(first.solid), deviation = 0;
            let edges = first.edges, delta = first.delta;
            for (const part of parts) {
                if (part.left <= last.left || part.left <= last.right-first.h*.12 || part.ink !== first.ink) continue;
                if (part.left-last.right > first.h*.9) break;
                const shift = (part.left-first.left)*slope;
                const cap = Math.abs(part.top-first.top-shift);
                const base = Math.abs(part.bottom-first.bottom-shift);
                if (Math.max(cap, base) > first.h*.33+1) continue;
                top = Math.min(top, part.top);
                bottom = Math.max(bottom, part.bottom);
                deviation += cap+base;
                boxes += Number(part.solid);
                edges += part.edges;
                delta += part.delta;
                count++;
                last = part;
            }
            const span = last.right-first.left+1;
            if (count < 4 || boxes * 2 >= count || span < width*.13 || span < first.h*.95 || !edges) continue;
            const contrast = Math.min(1.3, delta / edges / 82);
            const prominence = Math.min(1, span/105) * Math.min(1.2, (first.h-6)/13);
            // Short words need near-parallel edges. Cap the evidence from long
            // runs so fences and branches cannot win on repetition alone.
            const irregularity = deviation/count/first.h;
            if (count <= 5 && irregularity > .125) continue;
            const penalty = 1 + (count <= 5 ? 3 : 4)*irregularity;
            const strength = Math.min(8, count-boxes*.5)*contrast*prominence / penalty;
            if (strength < 4.25 || (best && strength <= best.strength)) continue;
            best = {strength, x:first.left/width, y:top/height, width:span/width, height:(bottom-top+1)/height};
        }
    }
    return best;
}

const frames = new Map();
const pending = new WeakMap();
if (typeof WorkerGlobalScope !== 'undefined' && self instanceof WorkerGlobalScope && self.location.hash === '#title') {
    self.onmessage = ({data}) => {
        const [gray, w, h, alpha, lw, lh, scene] = data;
        const match = embeddedTitle(gray, w, h, alpha, lw, lh);
        self.postMessage(match && match.score >= .475 ? match : titleLettering(scene));
    };
}

function frameTitle(root) {
    const image = root.querySelector('.tl-detail-media-stage--landscape img.tl-detail-media-stage__background');
    const logo = root.querySelector('img.tl-detail-hero__logo');
    const region = logo?.dataset.titleRegion;
    const key = image?.naturalWidth && logo?.naturalWidth && image.complete && logo.complete
        ? JSON.stringify([image.currentSrc, logo.currentSrc, region]) : null;
    const task = pending.get(root);
    if (task && task.key !== key) {
        clearTimeout(task.timer);
        task.worker.terminate();
        pending.delete(root);
    }
    logo?.classList.remove('embedded-title');
    if (!key || task?.key === key) return;
    try {
        if (region) {
            const [x, y, width, height] = region.split(',').map(Number);
            if ([x,y,width,height].every(Number.isFinite)) {
                if (width > 0 && height > 0 && titleVisible({x,y,width,height}, image))
                    logo.classList.add('embedded-title');
                return;
            }
        }
        if (!frames.has(key)) {
            const canvas = document.createElement('canvas');
            const read = (source,width) => {
                canvas.width = width;
                canvas.height = Math.max(1, Math.min(width*2, Math.round(width*source.naturalHeight/source.naturalWidth)));
                const ctx = canvas.getContext('2d', {willReadFrequently:true});
                ctx.drawImage(source,0,0,width,canvas.height);
                return ctx.getImageData(0,0,width,canvas.height).data;
            };
            const scene = read(image,240), h = canvas.height;
            const gray = Uint8Array.from({length:240*h}, (_,i) => (scene[i*4]+2*scene[i*4+1]+scene[i*4+2])/4);
            const lettering = read(image,480);
            const mark = read(logo,320);
            const alpha = Uint8Array.from({length:320*canvas.height}, (_,i) => mark[4*i+3]);
            // A full multiscale search can take several frames. Never block scrolling
            // or input, and discard stale results after selection changes.
            const worker = new Worker(new URL('#title', import.meta.url), {type:'module'});
            const finish = match => {
                worker.terminate();
                if (pending.get(root)?.worker !== worker) return;
                clearTimeout(pending.get(root).timer);
                pending.delete(root);
                if (frames.size >= 48) frames.delete(frames.keys().next().value);
                frames.set(key, match);
                if (root.isConnected) frameTitle(root);
            };
            pending.set(root, {key, worker, timer: setTimeout(() => finish(null), 8000)});
            worker.onmessage = event => finish(event.data);
            worker.onerror = () => finish(null);
            worker.postMessage([gray,240,h,alpha,320,canvas.height,lettering], [gray.buffer,alpha.buffer,lettering.buffer]);
            return;
        }
        const match = frames.get(key);
        if (!match) return;
        if (titleVisible(match, image)) logo.classList.add('embedded-title');
    } catch { /* A remote image can be displayed even when canvas sampling is blocked. */ }
}

// Account for layout rounding by at most one rendered pixel on each side.
export function titleVisible(box, image) {
    if (!image.clientWidth || !image.clientHeight) return false;
    const scale = Math.max(image.clientWidth / image.naturalWidth, image.clientHeight / image.naturalHeight);
    const w = image.naturalWidth * scale, h = image.naturalHeight * scale;
    const left = (w - image.clientWidth) / 2;
    return box.x*w >= left-1 && (box.x+box.width)*w <= w-left+1 &&
        (box.y+box.height)*h <= image.clientHeight+1;
}

const selector = 'img.tl-detail-media-stage__background, img.tl-detail-media-stage__cover';
function applyWash(image) {
    const root = image.closest?.('.tl-detail-stage');
    if (root && image.matches?.(selector + ', img.tl-detail-hero__logo')) {
        const schedule = window.requestIdleCallback || window.requestAnimationFrame;
        schedule(() => { if (root.isConnected) frameTitle(root); });
    }
    if (!image.matches?.(selector)) return;
    const stage = image.closest('.tl-detail-media-stage');
    if (!stage || (image.matches('.tl-detail-media-stage__cover') &&
        !stage.matches('.tl-detail-media-stage--artwork-fallback'))) return;
    const surface = stage.closest('.cinematic-hero-surface') ?? root ?? stage;
    surface.style.removeProperty('--hero-wash-accent');
    surface.style.removeProperty('--hero-bg-rgb');
    stage.style.removeProperty('--artwork-wash-rgb');
    if (!image.naturalWidth) return;
    const canvas = document.createElement('canvas');
    canvas.width = 48;
    canvas.height = 32;
    try {
        const context = canvas.getContext('2d');
        if (!context) return;
        context.drawImage(image, 0, 0, canvas.width, canvas.height);
        const wash = sampleWash(context.getImageData(0, 0, canvas.width, canvas.height).data);
        if (wash) {
            stage.style.setProperty('--artwork-wash-rgb', wash.join(', '));
            for (const variable of ['bg','backdrop-top','backdrop-middle','backdrop-bottom','surface','shadow']) {
                const factor = variable === 'shadow' ? .42 : variable === 'backdrop-bottom' ? .6 : 1;
                surface.style.setProperty('--hero-' + variable + '-rgb', wash.map(v => Math.round(v*factor)).join(', '));
            }
            surface.style.setProperty('--hero-wash-accent', 'rgb(' + wash.join(', ') + ')');
        }
    } catch {
        // Cross-origin images may render without permitting canvas reads.
    }
}

if (typeof document !== 'undefined') {
    // Blazor may supply a cached decision without changing either image URL.
    if (typeof MutationObserver !== 'undefined') {
        new MutationObserver(records => {
            for (const record of records) applyWash(record.target);
        }).observe(document, { subtree: true, attributes: true, attributeFilter: ['data-title-region'] });
    }
    document.addEventListener('load', event => applyWash(event.target), true);
    document.addEventListener('error', event => applyWash(event.target), true);
    window.addEventListener('resize', () => document.querySelectorAll('.tl-detail-stage').forEach(frameTitle));
    document.querySelectorAll(selector).forEach(applyWash);
}
