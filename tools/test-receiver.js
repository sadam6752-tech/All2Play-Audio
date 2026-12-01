'use strict';

// Test receiver for All2PlayAudio: the RaopReceiver of ioBroker.airplay-receiver, announced with mDNS. It decodes the
// (uncompressed) ALAC frames and checks that a 441 Hz sine arrives without gaps.
// Usage: node test-receiver.js <path of ioBroker.airplay-receiver> [name] [seconds]

const path = require('node:path');
const adapter = path.resolve(process.argv[2] || '.');
const name = process.argv[3] || 'All2PlayAudio Test';
const seconds = Number(process.argv[4] || 20);
const { RaopReceiver } = require(path.join(adapter, 'lib', 'receiver'));
const { Announcer } = require(path.join(adapter, 'lib', 'mdns'));
const { macFor } = require(path.join(adapter, 'lib', 'raop-crypto'));

const timers = {
    setTimeout: (cb, ms) => setTimeout(cb, ms),
    clearTimeout: h => clearTimeout(h),
    setInterval: (cb, ms) => setInterval(cb, ms),
    clearInterval: h => clearInterval(h),
};
const log = { debug() {}, info: m => console.log('rx:', m), warn: m => console.log('rx WARN:', m), error: m => console.log('rx ERROR:', m) };

/** Samples of an escape frame (stereo, 16 bit), null if it is not one. */
function decodeEscape(frame) {
    let bit = 0;
    const read = n => {
        let v = 0;
        for (let i = 0; i < n; i++) {
            v = v * 2 + ((frame[bit >> 3] >> (7 - (bit & 7))) & 1);
            bit++;
        }
        return v;
    };
    const element = read(3);
    read(4);
    read(12);
    const partial = read(1);
    read(2);
    const escape = read(1);
    if (element !== 1 || !escape) {
        return null;
    }
    const count = partial ? read(32) : 352;
    const s = new Int16Array(count * 2);
    for (let i = 0; i < count * 2; i++) {
        const v = read(16);
        s[i] = v >= 32768 ? v - 65536 : v;
    }
    return s;
}

(async () => {
    const receiver = new RaopReceiver({ name, mac: macFor(name), port: 0, holdMs: 300, idleMs: 1500, timers, log });
    const stats = { frames: 0, silent: 0, sine: 0, bad: 0, volumes: [], sessions: [], ends: 0, maxJump: 0 };
    let last = null;
    receiver.on('session', s => stats.sessions.push(s.client));
    receiver.on('volume', v => stats.volumes.push(v));
    receiver.on('end', () => stats.ends++);
    receiver.on('frame', f => {
        stats.frames++;
        if (!f) {
            stats.silent++;
            last = null;
            return;
        }
        const s = decodeEscape(f);
        if (!s) {
            stats.bad++;
            return;
        }
        let peak = 0;
        for (let i = 0; i < s.length; i += 2) {
            peak = Math.max(peak, Math.abs(s[i]));
            if (last !== null) {
                stats.maxJump = Math.max(stats.maxJump, Math.abs(s[i] - last));
            }
            last = s[i];
        }
        if (peak > 9000 && peak <= 10001) {
            stats.sine++;
        } else if (peak < 50) {
            stats.silent++;
        } else {
            stats.bad++;
        }
    });
    const port = await receiver.start();
    const announcer = new Announcer(e => console.log('mdns error', e.message));
    announcer.publish(macFor(name), name, port, e => console.log('mdns error', e.message));
    console.log(`READY ${name} on port ${port}`);
    await new Promise(r => setTimeout(r, seconds * 1000));
    console.log('STATS ' + JSON.stringify(stats));
    await announcer.close();
    await receiver.stop?.();
    process.exit(0);
})();
