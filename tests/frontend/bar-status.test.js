import { test } from 'node:test';
import assert from 'node:assert/strict';
import { connLevel, levelOf, hostBars, wantsLive, connParts, HostPoll } from '../../src/JulOS.Frontend/wwwroot/bar-status.js';

const ok = { connected: true, link: { busy: false, count: 0, lastAt: 0 }, sample: { reaction: 40, fps: 30, kbps: 800 } };

test('the dot is red without a connection or while reconnecting, yellow for a slow reaction or a recent reconnect, else green', () => {
  assert.equal(connLevel(ok, 1e9), 'ok');
  assert.equal(connLevel({ ...ok, connected: false }, 1e9), 'bad');
  assert.equal(connLevel({ ...ok, link: { busy: true, count: 1, lastAt: 1e9 } }, 1e9), 'bad');
  assert.equal(connLevel({ ...ok, sample: { reaction: 450 } }, 1e9), 'warn');
  assert.equal(connLevel({ ...ok, link: { busy: false, count: 2, lastAt: 1e9 - 60000 } }, 1e9), 'warn');
  assert.equal(connLevel({ ...ok, link: { busy: false, count: 2, lastAt: 1e9 - 600000 } }, 1e9), 'ok');
});
test('an idle screen and no recent input are no reason for worry', () => {
  assert.equal(connLevel({ ...ok, sample: { reaction: null, fps: 0, kbps: 0 } }, 1e9), 'ok');
});
test('bars turn yellow at 75 and red at 90 percent, unknown has no colour', () => {
  assert.deepEqual([levelOf(10), levelOf(75), levelOf(89), levelOf(90), levelOf(null)], ['ok', 'warn', 'warn', 'bad', 'off']);
});
test('host bars: load per core, memory used, the root disk or the fullest', () => {
  const info = { load: [1.5, 1, 1], cpuCount: 4, memory: { totalBytes: 1000, availableBytes: 250 }, disks: [{ mount: '/data', percent: 91 }, { mount: '/', percent: 40 }] };
  assert.deepEqual(hostBars(info), { cpu: 38, ram: 75, disk: 40 });
  assert.deepEqual(hostBars({ ...info, disks: [{ mount: '/a', percent: 20 }, { mount: '/b', percent: 95 }] }).disk, 95);
});
test('missing values stay null and a load above the cores is cut at 100', () => {
  assert.deepEqual(hostBars({ cpuCount: 2, load: [8, 0, 0] }), { cpu: 100, ram: null, disk: null });
  assert.equal(hostBars(null), null);
});
test('only a host with an online agent that can sysinfo is asked', () => {
  assert.equal(wantsLive({ agent: { online: true, caps: ['sysinfo'] } }), true);
  assert.equal(wantsLive({ agent: { online: false, caps: ['sysinfo'] } }), false);
  assert.equal(wantsLive({ agent: { online: true, caps: ['docker'] } }), false);
  assert.equal(wantsLive({}), false);
  assert.equal(wantsLive(null), false);
});
test('connection numbers as short pieces', () => {
  assert.deepEqual(connParts({ fps: 29.6, reaction: 41, kbps: 800 }, (k) => k + 'k'), ['30', '41 ms', '800k']);
  assert.deepEqual(connParts({ fps: 0, reaction: null, kbps: 0 }, (k) => k + 'k'), ['0', '–', '0k']);
  assert.deepEqual(connParts(null, String), []);
});
test('the poll asks once per beat, never twice at the same time, and pauses after an error', async () => {
  let t = 0, calls = 0, shown = [];
  let release;
  const p = new HostPoll({ now: () => t, pauseMs: 30000, onInfo: (i) => shown.push(i), fetchInfo: () => { calls++; return new Promise((r) => { release = () => r({ state: 'ok', info: { n: calls } }); }); } });
  const first = p.tick('h1');
  assert.equal(await p.tick('h1'), false);              // eine ist unterwegs
  release(); await first;
  t = 1000; assert.equal(await p.tick('h1'), false);     // zu frueh
  t = 3000; const second = p.tick('h1'); release(); assert.equal(await second, true);
  assert.equal(calls, 2);
  assert.deepEqual(shown.at(-1), { n: 2 });
  assert.equal(await p.tick(null), false);               // niemand soll gefragt werden
  assert.equal(shown.at(-1), null);
});
test('after an error the poll pauses, a different host starts at once', async () => {
  let t = 0, calls = 0, fail = true;
  const p = new HostPoll({ now: () => t, pauseMs: 30000, onInfo: () => {}, fetchInfo: async () => { calls++; if (fail) throw new Error('429'); return { state: 'ok', info: {} }; } });
  await p.tick('h1'); fail = false;
  t = 10000; assert.equal(await p.tick('h1'), false);
  t = 31000; assert.equal(await p.tick('h1'), true);
  assert.equal(await p.tick('h2'), true);
  assert.equal(calls, 3);
});
test('an answer that arrives after the host changed is dropped', async () => {
  let release, shown = [];
  const p = new HostPoll({ now: () => 0, onInfo: (i) => shown.push(i), fetchInfo: () => new Promise((r) => { release = () => r({ state: 'ok', info: { late: true } }); }) });
  const a = p.tick('h1');
  p.hostId = 'h2';
  release(); await a;
  assert.ok(!shown.some((i) => i && i.late));
});
