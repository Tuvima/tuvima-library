// A width kept between the column's smallest and largest allowed size.
export function clampWidth(width, min, max) {
    return Math.min(Math.max(width, min), max);
}

// The width after the pointer moved by `delta` pixels from where the drag began, rounded to whole pixels and kept within the limits.
export function widthFromDelta(startWidth, delta, min, max) {
    return clampWidth(Math.round(startWidth + delta), min, max);
}
