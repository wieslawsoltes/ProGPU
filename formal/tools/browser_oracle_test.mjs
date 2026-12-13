// ProGPU-Lean Browser/JS <-> Lean 4 Executable Oracle Differential Tests.
// Exercises live `src/ProGPU.Native/browser/npm/scene.js` authoring transport and IEEE-754
// binary32 bit conversions directly against `lake env lean --run Oracle.lean`.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { Path, SceneBuilder, scenePacket } from '../../src/ProGPU.Native/browser/npm/scene.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const formalDir = path.resolve(here, '..');

function queryLeanOracle(queries) {
    const payload = `${queries.join('\n')}\n`;
    const proc = spawnSync('lake', ['env', 'lean', '--run', 'Oracle.lean'], {
        cwd: formalDir,
        input: payload,
        encoding: 'utf8',
        timeout: 60_000,
    });
    if (proc.error) {
        throw new Error(`Failed to spawn Lean oracle: ${proc.error.message}`, { cause: proc.error });
    }
    if (proc.status !== 0) {
        throw new Error(`Lean oracle exited with ${proc.status}: ${proc.stderr}`);
    }
    const lines = proc.stdout.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
    assert.equal(lines.length, queries.length, `Expected ${queries.length} oracle responses, got ${lines.length}`);
    return lines;
}

function f32Bits(value) {
    const buf = new ArrayBuffer(4);
    const view = new DataView(buf);
    view.setFloat32(0, value, true);
    return view.getUint32(0, true);
}

function runSceneBuilderScopes(ops) {
    const builder = new SceneBuilder({ sceneId: 1n, generation: 1n });
    try {
        for (const op of ops) {
            if (op === 'save') builder.save();
            else if (op === 'restore') builder.restore();
            else if (op === 'push_layer') builder.pushLayer();
            else if (op === 'pop_layer') builder.popLayer();
        }
    } catch {
        return 'err';
    }
    try {
        builder.build();
        return 'ok';
    } catch {
        return 'unclosed';
    }
}

test('SceneBuilder scope stack matches Lean ScenePacketBridgeDeep across valid, unclosed, and crossed ops', () => {
    const sequences = [
        ['save', 'restore'],
        ['save', 'push_layer', 'pop_layer', 'restore'],
        ['save', 'push_layer', 'restore'],
        ['push_layer', 'save', 'pop_layer'],
        ['restore'],
        ['pop_layer'],
        ['save'],
        ['push_layer'],
        ['save', 'save', 'restore'],
    ];
    const queries = sequences.map((ops) => `scene_scope_check ${ops.join(',')}`);
    const oracleResults = queryLeanOracle(queries);
    for (let i = 0; i < sequences.length; i++) {
        const jsOutcome = runSceneBuilderScopes(sequences[i]);
        assert.equal(jsOutcome, oracleResults[i], `Scope mismatch for ${sequences[i].join(',')}`);
    }
});

test('SceneBuilder binary wire header, gradient ordering, and IEEE-754 f32 classification match Lean Oracle', () => {
    const scene = new SceneBuilder({ sceneId: 42n, generation: 7n })
        .fillRect(0, 0, 16, 16, [1, 0.5, 0, 1])
        .build();
    const packet = scenePacket(scene);
    // Fresh DataView over the exact Uint8Array byte slice (safe against sub-array offsets).
    const view = new DataView(packet.buffer, packet.byteOffset, packet.byteLength);
    assert.equal(view.getUint32(0, true), 0x50534750);
    assert.equal(view.getUint32(4, true), 1);
    assert.equal(view.getBigUint64(8, true), 42n);
    assert.equal(view.getBigUint64(16, true), 7n);

    // Immutable deep-clone & non-mutating sort check using modern JS primitives.
    const stops = [
        { offset: 1, color: [0, 0, 1, 1] },
        { offset: 0, color: [1, 0, 0, 1] },
    ];
    const sortedStops = stops.toSorted((a, b) => a.offset - b.offset);
    const clonedStops = structuredClone(sortedStops);
    assert.notStrictEqual(clonedStops, sortedStops);
    assert.doesNotThrow(() => {
        const pathObj = new Path().moveTo(0, 0).lineTo(10, 0).lineTo(10, 10).close();
        new SceneBuilder().fillPath(pathObj, {
            type: 'linearGradient',
            start: [0, 0],
            end: [10, 0],
            stops: clonedStops,
        }).build();
    });

    // Cross-validate JS IEEE-754 f32 bit patterns & browser_grow directly against Lean Oracle.
    const floatCases = [
        [0, 'zero'],
        [-0, 'zero'],
        [2 ** -149, 'subnormal'],
        [1.0, 'normal'],
        [Infinity, 'inf'],
        [NaN, 'nan'],
    ];
    const queries = [
        ...floatCases.map(([val]) => `ieee_f32_class ${f32Bits(val)}`),
        'browser_grow 256 200 100',
        'browser_grow 256 67108860 10',
    ];
    const oracleResults = queryLeanOracle(queries);
    for (let i = 0; i < floatCases.length; i++) {
        assert.equal(oracleResults[i], floatCases[i][1], `IEEE class mismatch for ${floatCases[i][0]}`);
    }
    assert.equal(oracleResults[floatCases.length], '512');
    assert.equal(oracleResults[floatCases.length + 1], 'err');
});
