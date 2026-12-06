// Standard Web Gamepad API -> the same normalized gamepad layout used by GLFW and SDL.
// One sender is owned by each viewport; dispose stops polling and releases its connections.
window.overcoreGamepads = (() => {
    'use strict';
    function start(send, enabled = () => true) {
        let disposed = false;
        let frame = 0;
        let wasEnabled = false;
        const known = new Map();
        const waiting = new Set();
        const number = (value, min, max) => Number.isFinite(value)
            ? Math.round(Math.max(min, Math.min(max, value)) * 1000) / 1000 : 0;
        function reset() {
            for (const index of known.keys()) send({ type: 'gamepad', index, connected: false });
            known.clear();
            waiting.clear();
            wasEnabled = false;
        }
        function poll() {
            if (disposed) return;
            try {
                const active = enabled();
                const pads = typeof navigator.getGamepads === 'function' ? navigator.getGamepads() : [];
                const connected = new Set();
                for (const pad of pads) {
                    if (!pad || !pad.connected || pad.mapping !== 'standard' || pad.index < 0 || pad.index >= 16) continue;
                    const index = pad.index;
                    connected.add(index);
                    if (!active || !wasEnabled || !known.has(index)) waiting.add(index);
                    if (!active) continue;
                    const axes = Array.from({ length: 4 }, (_, i) => number(pad.axes[i] ?? 0, -1, 1));
                    const buttons = Array.from({ length: 17 }, (_, i) => number(pad.buttons[i]?.value ?? 0, 0, 1));
                    const neutral = axes.every(value => Math.abs(value) < 0.15) && buttons.every(value => value < 0.15);
                    if (known.has(index) && JSON.parse(known.get(index)).name !== String(pad.id).slice(0, 128)) {
                        send({ type: 'gamepad', index, connected: false });
                        known.delete(index);
                        waiting.add(index);
                    }
                    // Focus regain/connection must not turn an already-held button into a fresh gameplay press.
                    if (waiting.has(index)) {
                        if (!neutral) continue;
                        waiting.delete(index);
                    }
                    const message = { type: 'gamepad', index, connected: true, name: String(pad.id).slice(0, 128), axes, buttons };
                    const serialized = JSON.stringify(message);
                    if (known.get(index) !== serialized) {
                        send(message);
                        known.set(index, serialized);
                    }
                }
                for (const index of known.keys()) {
                    if (!connected.has(index)) {
                        send({ type: 'gamepad', index, connected: false });
                        known.delete(index);
                        waiting.delete(index);
                    }
                }
                wasEnabled = active;
            } catch (_) {
                // Webviews can deny the Gamepad permission/API. Keyboard/mouse remain fully usable.
            }
            frame = window.requestAnimationFrame(poll);
        }
        frame = window.requestAnimationFrame(poll);
        return {
            reset,
            dispose() {
                if (disposed) return;
                disposed = true;
                window.cancelAnimationFrame(frame);
                reset();
            }
        };
    }
    return { start };
})();
