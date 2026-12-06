'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../../src/OvercoreEditorPhotino/wwwroot/js/gamepads.js'), 'utf8');
let frames, pads, nextId, sent, active;
function load() {
    frames = new Map(); pads = []; nextId = 0; sent = []; active = true;
    const window = {
        requestAnimationFrame(callback) { frames.set(++nextId, callback); return nextId; },
        cancelAnimationFrame(id) { frames.delete(id); }
    };
    vm.runInNewContext(source, { window, navigator: { getGamepads: () => pads } });
    return window.overcoreGamepads.start(message => sent.push(JSON.parse(JSON.stringify(message))), () => active);
}
function tick() {
    const callbacks = [...frames.values()]; frames.clear();
    for (const callback of callbacks) callback();
}
function pad(overrides = {}) {
    return Object.assign({ index: 0, connected: true, mapping: 'standard', id: 'Pad', axes: [0, 0, 0, 0], buttons: Array.from({ length: 17 }, () => ({ value: 0 })) }, overrides);
}
let tests = 0;
function test(name, run) {
    try { run(); tests++; console.log('PASS', name); }
    catch (error) { console.error('FAIL', name); throw error; }
}
test('publishes standard snapshots once, then only when state changes', () => {
    const sender = load(); pads = [pad()]; tick(); tick();
    assert.equal(sent.length, 1); assert.equal(sent[0].axes.length, 4); assert.equal(sent[0].buttons.length, 17);
    pads[0].buttons[0].value = 1; tick(); assert.equal(sent.length, 2); assert.equal(sent[1].buttons[0], 1);
    sender.dispose();
});
test('normalizes nonfinite/out-of-range values and quantizes jitter', () => {
    const sender = load(); pads = [pad()]; tick();
    pads[0].axes = [NaN, Infinity, 4, -4]; pads[0].buttons[0].value = 4; tick();
    assert.deepEqual(sent.at(-1).axes, [0, 0, 1, -1]); assert.equal(sent.at(-1).buttons[0], 1);
    const count = sent.length; pads[0].axes[0] = 0.00001; tick(); assert.equal(sent.length, count);
    sender.dispose();
});
test('unmapped joysticks and invalid indices are not mislabeled as standard controllers', () => {
    const sender = load(); pads = [pad({ mapping: '' }), pad({ index: 16 })]; tick(); assert.equal(sent.length, 0); sender.dispose();
});
test('a held control at connection must return to neutral before activation', () => {
    const sender = load(); const held = pad(); held.buttons[0].value = 1; pads = [held]; tick(); tick();
    assert.equal(sent.length, 0); held.buttons[0].value = 0; tick(); assert.equal(sent.length, 1);
    held.buttons[0].value = 1; tick(); assert.equal(sent.at(-1).buttons[0], 1); sender.dispose();
});
test('focus regain cannot synthesize a fresh press from a held controller', () => {
    const sender = load(); const controller = pad(); pads = [controller]; tick();
    active = false; controller.buttons[0].value = 1; tick(); const count = sent.length;
    active = true; tick(); assert.equal(sent.length, count);
    controller.buttons[0].value = 0; tick(); controller.buttons[0].value = 1; tick();
    assert.equal(sent.at(-1).buttons[0], 1); sender.dispose();
});
test('disconnect and disposal release connections and stop the animation loop', () => {
    const sender = load(); pads = [pad()]; tick(); pads = []; tick();
    assert.deepEqual(sent.at(-1), { type: 'gamepad', index: 0, connected: false });
    pads = [pad()]; tick(); sender.dispose(); assert.equal(frames.size, 0);
    assert.deepEqual(sent.at(-1), { type: 'gamepad', index: 0, connected: false });
    const count = sent.length; sender.dispose(); tick(); assert.equal(sent.length, count);
});
test('missing or denied Gamepad API never breaks viewport input', () => {
    frames = new Map(); let callback;
    const window = { requestAnimationFrame(fn) { callback = fn; return 1; }, cancelAnimationFrame() {} };
    vm.runInNewContext(source, { window, navigator: {} });
    const sender = window.overcoreGamepads.start(() => assert.fail('unexpected packet'));
    callback(); sender.dispose();
});
test('a replaced controller in the same slot is disconnected and must become neutral', () => {
    const sender = load(); pads = [pad()]; tick();
    const replacement = pad({ id: 'Replacement' }); replacement.buttons[0].value = 1; pads = [replacement]; tick();
    assert.deepEqual(sent.at(-1), { type: 'gamepad', index: 0, connected: false });
    const count = sent.length; tick(); assert.equal(sent.length, count);
    replacement.buttons[0].value = 0; tick(); assert.equal(sent.at(-1).name, 'Replacement'); sender.dispose();
});
test('reset forces a complete neutral snapshot after a socket reconnect', () => {
    const sender = load(); pads = [pad()]; tick(); sender.reset(); tick();
    assert.equal(sent.filter(message => message.connected).length, 2); sender.dispose();
});
console.log(`${tests} gamepad tests passed.`);
