// Runs the browser runtime's own resizeCanvas and writeCanvasMetrics, with the shared host
// script's measurePhysicalCanvas, over a fake canvas. No DOM, .NET or WebGPU is started.
// The scale reported to .NET must be the scale the framebuffer was sized with: the engine
// derives the logical size from the two, and a zoomed-out page has devicePixelRatio < 1
// while the framebuffer scale stays at 1 or above.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const assets = new URL('../src/ProGPU.Browser/BrowserAssets/', import.meta.url);
const context = vm.createContext({
  TextDecoder,
  MessageChannel: class { port1 = {}; port2 = {}; },
  addEventListener() {},
  devicePixelRatio: 1
});
// As a dispatcher worker the script defines its functions without starting the page.
vm.runInContext('globalThis.WorkerGlobalScope = class { static [Symbol.hasInstance]() { return true; } };', context);
const host = new vm.SourceTextModule(
  await readFile(new URL('progpu-browser-host.js', assets), 'utf8'), { context });
await host.link(() => { throw new Error('The host script has no imports.'); });
await host.evaluate();
const module = new vm.SourceTextModule(
  await readFile(new URL('progpu-browser.js', assets), 'utf8') +
  '\nexport { state, writeCanvasMetrics };' +
  '\nexport function setRuntimeForTest(value) { runtime = value; }',
  { context });
await module.link(specifier => {
  if (specifier.endsWith('/progpu-browser-host.js')) return host;
  return new vm.SyntheticModule(['dotnet'], function () {
    this.setExport('dotnet', () => { throw new Error('Unexpected .NET startup'); });
  }, { context });
});
await module.evaluate();
const { state, writeCanvasMetrics, setRuntimeForTest } = module.namespace;

const heap = new Uint8Array(64);
setRuntimeForTest({ localHeapViewU8: () => heap });
const cssWidth = 800, cssHeight = 600;
state.canvas = {
  width: 1,
  height: 1,
  getBoundingClientRect: () => ({ width: cssWidth, height: cssHeight })
};

function read(devicePixelRatio) {
  context.devicePixelRatio = devicePixelRatio;
  writeCanvasMetrics(16);
  const view = new DataView(heap.buffer, 16, 16);
  return {
    width: view.getUint32(0, true),
    height: view.getUint32(4, true),
    scale: view.getFloat64(8, true)
  };
}

for (const [devicePixelRatio, scale] of [[1, 1], [2, 2], [1.25, 1.25], [0.75, 1], [0.5, 1], [0.25, 1]]) {
  const metrics = read(devicePixelRatio);
  assert.deepEqual(metrics, {
    width: Math.round(cssWidth * scale),
    height: Math.round(cssHeight * scale),
    scale
  }, `devicePixelRatio ${devicePixelRatio}`);
  assert.equal(state.canvas.width, metrics.width);
  assert.equal(state.canvas.height, metrics.height);
  // What the engine computes: the logical size is the framebuffer size over the reported scale.
  assert.equal(metrics.width / metrics.scale, cssWidth, `logical width at devicePixelRatio ${devicePixelRatio}`);
  assert.equal(metrics.height / metrics.scale, cssHeight, `logical height at devicePixelRatio ${devicePixelRatio}`);
}

// The error comes from the script's own realm, so compare its name.
assert.throws(() => writeCanvasMetrics(60), { name: 'RangeError' });
console.log('ProGPU browser canvas metrics report the framebuffer scale.');
