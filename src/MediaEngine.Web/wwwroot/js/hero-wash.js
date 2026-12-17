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

const selector = 'img.tl-detail-media-stage__background, img.tl-detail-media-stage__cover';
function applyWash(image) {
    const root = image.closest?.('.tl-detail-stage');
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
    document.addEventListener('load', event => applyWash(event.target), true);
    document.addEventListener('error', event => applyWash(event.target), true);
    document.querySelectorAll(selector).forEach(applyWash);
}
