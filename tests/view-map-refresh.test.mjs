import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

test('date-filtered markers refresh while Journey source is loading, including zero results', () => {
  const source = fs.readFileSync(new URL('../src/MediaEngine.Web/wwwroot/js/view-map.js', import.meta.url), 'utf8')
    .replace(/^import .*;\r?\n/m, '').replace(/^export /gm, '');
  const element = () => ({ children: [], style: { setProperty() {} }, classList: { add() {} },
    appendChild(child) { this.children.push(child); }, prepend(child) { this.children.unshift(child); },
    setAttribute() {}, addEventListener() {} });
  let removed = 0;
  class Marker {
    constructor({ element }) { this.element = element; }
    setLngLat() { return this; }
    addTo() { return this; }
    getElement() { return this.element; }
    remove() { removed++; }
  }
  let loaded = true;
  const state = { mode: 'atlas', journeyEnabled: true, markers: [], overviewLabels: [], hotspots: [],
    map: { getZoom: () => 8, project: () => ({ x: 100, y: 100 }),
      loaded: () => loaded, isStyleLoaded: () => loaded,
      getSource: () => ({ setData() { loaded = false; } }) } };
  const container = {};
  const context = vm.createContext({ maplibregl: { setWorkerUrl() {}, Marker },
    document: { createElement: element }, state, container, Intl, console });
  vm.runInContext(source + '\nstates.set(container, state);', context);
  const hotspot = count => ({ key: 'chicago', name: 'Chicago', latitude: 41.88, longitude: -87.63,
    assetCount: count, imageCount: count, videoCount: 0, earliestAt: '2022-01-01' });
  context.updateHotspots(container, [hotspot(10)]);
  assert.equal(loaded, false);
  assert.equal(state.markers.length, 1);
  assert.equal(state.markers[0].element.children[0].children[0].textContent, '10');
  context.updateHotspots(container, [hotspot(2)]);
  assert.equal(state.markers[0].element.children[0].children[0].textContent, '2');
  context.updateHotspots(container, []);
  assert.equal(state.markers.length, 0);
  assert.equal(removed, 2);
  context.updateHotspots(container, [hotspot(10)]);
  assert.equal(state.markers[0].element.children[0].children[0].textContent, '10');
});

test('area selections use the live viewport or current map center, including the offline map', () => {
  const source = fs.readFileSync(new URL('../src/MediaEngine.Web/wwwroot/js/view-map.js', import.meta.url), 'utf8')
    .replace(/^import .*;\r?\n/m, '').replace(/^export /gm, '');
  const container = {};
  let longitude = -87.6298;
  const state = { map: {
    getBounds: () => ({ getSouth: () => -82, getWest: () => -195, getNorth: () => 84, getEast: () => 194 }),
    getCenter: () => ({ lat: 41.8781, lng: longitude })
  } };
  const context = vm.createContext({ maplibregl: { setWorkerUrl() {} }, container, state });
  vm.runInContext(source + '\nstates.set(container, state);', context);
  assert.equal(context.readArea({}, 5), null);
  assert.equal(context.readArea(container, 0), '-82.000000, -180.000000, 84.000000, 180.000000');
  assert.equal(context.readArea(container, 5), '41.878100, -87.629800, 5');
  longitude = 2.5;
  assert.equal(context.readArea(container, 25), '41.878100, 2.500000, 25');
});
