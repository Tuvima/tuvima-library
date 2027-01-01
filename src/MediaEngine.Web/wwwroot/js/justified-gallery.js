const observers = new WeakMap();

// Bounded box ratios protect extreme assets; their image uses contain, never stretching.
export function rows(ratios, width, target = 160, gap = 7) {
  const result = [];
  let pending = [], sum = 0;
  for (const ratio of ratios) {
    const aspect = Math.min(4, Math.max(.2, Number.isFinite(ratio) && ratio > 0 ? ratio : 1));
    pending.push(aspect); sum += aspect;
    if (sum * target + gap * (pending.length - 1) >= width) {
      const height = Math.max(1, (width - gap * (pending.length - 1)) / sum);
      result.push(pending.map(value => ({ width: value * height, height })));
      pending = []; sum = 0;
    }
  }
  if (pending.length) {
    const height = Math.min(target, Math.max(1, (width - gap * (pending.length - 1)) / sum));
    result.push(pending.map(value => ({ width: value * height, height })));
  }
  return result;
}

// Aim for roughly 8/4/3 across on desktop and 4/3/2 on a phone.
// The row algorithm still uses each photo's intrinsic proportions.
export function photoRowHeight(width, density) {
  const columns = width < 600 ? [4, 3, 2] : width < 1000 ? [6, 4, 3] : [8, 4, 3];
  const index = density === 'compact' ? 0 : density === 'relaxed' ? 2 : 1;
  return width / (columns[index] * 1.25);
}

// Avoid leaving one photo stranded when the preceding row can share a tile.
// Recompute both rows at their natural ratios, without stretching a lone item.
export function photoRows(ratios, width, density, gap) {
  const target = photoRowHeight(width, density);
  const layout = rows(ratios, width, target, gap);
  if (layout.at(-1)?.length === 1 && layout.at(-2)?.length >= 3) {
    const last = layout.at(-1);
    const before = layout.at(-2);
    last.unshift(before.pop());
    for (const row of [before, last]) {
      const sum = row.reduce((total, box) => total + box.width / box.height, 0);
      const height = Math.min(target * 1.5, (width - gap * (row.length - 1)) / sum);
      for (const box of row) {
        box.width = height * (box.width / box.height);
        box.height = height;
      }
    }
  }
  return layout;
}

export function observe(anchor) {
  const root = anchor?.parentElement;
  if (!root) return;
  if (observers.has(root)) { observers.get(root).layout(); return; }
  const layout = () => {
    const width = root.clientWidth;
    if (!width) return;
    const tiles = [...root.children].filter(tile => !tile.hasAttribute('data-gallery-observer'));
    const ratios = tiles.map(tile => {
      const css = getComputedStyle(tile);
      return parseFloat(css.getPropertyValue('--view-aspect') || css.getPropertyValue('--artwork-gallery-aspect')) || 1;
    });
    const immersive = root.closest('.view-immersive');
    const density = root.closest('.view-density--compact') ? 'compact'
      : root.closest('.view-density--relaxed') ? 'relaxed' : 'comfortable';
    const gap = immersive ? (width < 600 ? 2 : 3) : 7;
    const target = width < 600 || density === 'compact' ? 128 : density === 'relaxed' ? 192 : 160;
    root.style.cssText = 'display:flex;flex-wrap:wrap;gap:' + gap + 'px;align-items:flex-start;min-width:0';
    const boxes = (immersive ? photoRows(ratios, width, density, gap) : rows(ratios, width, target, gap)).flat();
    tiles.forEach((tile, index) => {
      const box = boxes[index];
      tile.style.flex = `0 0 ${box.width}px`;
      tile.style.width = `${box.width}px`;
      tile.style.height = `${box.height}px`;
      tile.style.minWidth = '0'; tile.style.maxWidth = 'none'; tile.style.boxSizing = 'border-box';
      if (ratios[index] > 4 || ratios[index] < .2) {
        const img = tile.querySelector('img');
        if (img) img.style.objectFit = 'contain';
      }
    });
  };
  let previousWidth = -1;
  const observer = new ResizeObserver(() => {
    if (root.clientWidth === previousWidth) return;
    previousWidth = root.clientWidth;
    layout();
  });
  observer.observe(root); observers.set(root, { observer, layout }); layout();
}
export function disconnect(anchor) { const root = anchor?.parentElement; observers.get(root)?.observer.disconnect(); observers.delete(root); }
