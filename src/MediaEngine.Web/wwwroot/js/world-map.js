const maps = new WeakMap();
export function clear(host) {
    maps.get(host)?.destroy();
    maps.delete(host);
}
export function fit(host) { maps.get(host)?.fit(undefined, 20); }
export function draw(host, owner, current, nodes, edges, path) {
    clear(host);
    if (!host?.isConnected || !nodes.length) return;
    const marked = new Set(path);
    const cy = window.cytoscape({
        container: host,
        elements: [
            ...nodes.map(data => ({ data, classes: data.id === current ? 'current' : '' })),
            ...edges.map(data => ({ data, classes: marked.has(data.id) ? 'path' : '' }))
        ],
        layout: {
            name: 'concentric', animate: false, padding: 20, minNodeSpacing: 36,
            concentric: node => node.id() === current ? 2 : 1, levelWidth: () => 1,
            // Two outer nodes must not draw their mutual edge through the center.
            ...(nodes.length === 3 ? { sweep: Math.PI / 2 } : {})
        },
        style: [
            { selector: 'node', style: { label: 'data(label)', 'background-color': '#c1b8ff', color: '#171525',
                shape: 'round-rectangle', width: 112, height: 50,
                'font-size': 14, 'text-valign': 'center', 'text-wrap': 'ellipsis', 'text-max-width': 100 } },
            { selector: 'node.current', style: { 'background-color': '#57e3d5', 'border-width': 3, 'border-color': '#fff' } },
            { selector: 'edge', style: { width: 2, 'line-color': '#817b9c', 'curve-style': 'bezier',
                'target-arrow-shape': 'triangle', 'target-arrow-color': '#817b9c' } },
            { selector: 'edge.path', style: { width: 4, 'line-color': '#57e3d5', 'target-arrow-color': '#57e3d5' } }
        ]
    });
    maps.set(host, cy);
    cy.on('tap', 'node', event => owner.invokeMethodAsync('SelectEntry', event.target.id()));
    const observer = new ResizeObserver(() => { if (!cy.destroyed()) cy.resize(); });
    observer.observe(host);
    cy.on('destroy', () => observer.disconnect());
}
