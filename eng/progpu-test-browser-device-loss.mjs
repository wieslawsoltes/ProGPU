// Runs the browser runtime's own reloadAfterDeviceLoss over a fake page. No DOM, .NET or WebGPU
// is started. A lost device is rebuilt by reloading the page, but only once: a browser that
// loses the device again right after such a reload must get a report, not another reload.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const assets = new URL('../src/ProGPU.Browser/BrowserAssets/', import.meta.url);
const source = await readFile(new URL('progpu-browser.js', assets), 'utf8');
const hostSource = await readFile(new URL('progpu-browser-host.js', assets), 'utf8');

// One page: the session storage outlives a reload, the clock is the test's.
async function loadPage(sessionStorage, clock) {
  const page = { reloads: 0, statuses: [] };
  const context = vm.createContext({
    TextDecoder,
    MessageChannel: class { port1 = {}; port2 = {}; },
    addEventListener() {},
    devicePixelRatio: 1,
    sessionStorage,
    location: { reload: () => { page.reloads++; } },
    setTimeout: callback => { callback(); return 0; },
    // As a dispatcher worker the script reports a status by posting it.
    postMessage: message => { if (message.type === 'status') page.statuses.push(message.title); },
    console: { error() {} }
  });
  // As a dispatcher worker the script defines its functions without starting the page.
  vm.runInContext('globalThis.WorkerGlobalScope = class { static [Symbol.hasInstance]() { return true; } };', context);
  context.testClock = clock;
  vm.runInContext('Date.now = () => globalThis.testClock.now;', context);
  const host = new vm.SourceTextModule(hostSource, { context });
  await host.link(() => { throw new Error('The host script has no imports.'); });
  await host.evaluate();
  const module = new vm.SourceTextModule(source + '\nexport { reloadAfterDeviceLoss };', { context });
  await module.link(specifier => {
    if (specifier.endsWith('/progpu-browser-host.js')) return host;
    return new vm.SyntheticModule(['dotnet'], function () {
      this.setExport('dotnet', () => { throw new Error('Unexpected .NET startup'); });
    }, { context });
  });
  await module.evaluate();
  page.lose = () => module.namespace.reloadAfterDeviceLoss('unknown: lost.');
  return page;
}

function storage() {
  const values = new Map();
  return { getItem: key => values.has(key) ? values.get(key) : null, setItem: (key, value) => { values.set(key, String(value)); } };
}

// A browser that loses the device right after every start: one reload, then a report.
{
  const session = storage(), clock = { now: 1_000_000 };
  const first = await loadPage(session, clock);
  first.lose();
  assert.equal(first.reloads, 1);
  assert.deepEqual(first.statuses, ['WebGPU device lost']);
  for (const later of [1_500, 15_000, 29_999]) {
    clock.now = 1_000_000 + later;
    const next = await loadPage(session, clock);
    next.lose();
    assert.equal(next.reloads, 0, `a loss ${later} ms after the reload`);
    assert.deepEqual(next.statuses, ['WebGPU device lost again']);
  }
  // A loss long after the reload is a new one and is repaired again.
  clock.now = 1_000_000 + 30_000;
  const muchLater = await loadPage(session, clock);
  muchLater.lose();
  assert.equal(muchLater.reloads, 1);
  assert.deepEqual(muchLater.statuses, ['WebGPU device lost']);
}

// A page that cannot note the reload does not start one: nothing could stop the next.
for (const broken of [
  undefined,
  { getItem: () => null, setItem() {} },
  { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); } }
]) {
  const page = await loadPage(broken, { now: 1_000_000 });
  page.lose();
  assert.equal(page.reloads, 0);
  assert.deepEqual(page.statuses, ['WebGPU device not restored']);
}

console.log('ProGPU browser device loss reloads the page once.');
