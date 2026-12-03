// The approval screens (approvals-logic.js, the push text in sw-push.js, the bell rows in noticefeed.js): pure logic only; the page itself is checked by running it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import vm from 'node:vm';
import { clip, tidy, cut, humanTool, askTitle, valueRows, badgeOf, ago, splitDays, parseHash, resultKeys, levelRows, bellEntry, canDecide, isOpen, MAX_ROWS, MAX_VALUE, MAX_TEXT } from '../../src/JulOS.Frontend/wwwroot/approvals-logic.js';
import DE from '../../src/JulOS.Frontend/wwwroot/i18n/de.js';
import EN from '../../src/JulOS.Frontend/wwwroot/i18n/en.js';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'src', 'JulOS.Frontend', 'wwwroot');
const ID = '0f8fad5b-d9cb-469f-a165-70867728950e';

test('a tool without a title is named in words; a title from the app wins; control characters never get through', () => {
  assert.equal(humanTool('save_item'), 'Save item');
  assert.equal(humanTool('setItemDone'), 'Set item done');
  assert.equal(humanTool('a.b-c'), 'A b c');
  assert.equal(humanTool(''), '');
  assert.equal(askTitle({ tool: 'delete_folder' }), 'Delete folder');
  assert.equal(askTitle({ tool: 'x', title: 'Aufgabe hinzufügen' }), 'Aufgabe hinzufügen');
  assert.equal(clip('a\u0000b\u202ec\nd'), 'a bc d');
  assert.equal(clip(null), '');
});

test('invisible marks are removed, white space runs collapse, and nothing is cut without a mark', () => {
  const zw = ['\u00ad', '\u200b', '\u200c', '\u200d', '\u200e', '\u200f', '\ufeff', '\u202a', '\u202b', '\u202c', '\u202d', '\u202e', '\u2066', '\u2067', '\u2068', '\u2069', '\u2060', '\u061c'];
  for (const c of zw) assert.equal(tidy(`rm${c}-rf`), 'rm-rf', 'U+' + c.codePointAt(0).toString(16));
  assert.equal(tidy('a\u2028b\u2029c'), 'a b c');                                   // line and paragraph separators are white space
  assert.equal(tidy('a' + ' '.repeat(5000) + '\n\t\u00a0' + 'b'), 'a b');            // padding cannot push the rest out of view
  assert.deepEqual(cut('x'.repeat(10), 4), { text: 'xxxx', more: 6, full: 'x'.repeat(10) });
  assert.deepEqual(cut('short', 40), { text: 'short', more: 0, full: 'short' });
  assert.equal(cut('😀'.repeat(5), 3).text, '😀😀😀'); assert.equal(cut('😀'.repeat(5), 3).more, 2);   // by character, never in the middle of one
  assert.equal(clip('x'.repeat(130), 120), 'x'.repeat(120) + '\u2026');              // a cut name always shows its ellipsis
  assert.equal(clip('x'.repeat(120), 120), 'x'.repeat(120));
});

test('values: an object becomes rows, anything else one row; every cut is counted; show all gives everything; markup stays text', () => {
  const r = valueRows('{"title":"Steuer","n":3,"ok":true,"x":null,"o":{"a":1}}');
  assert.deepEqual(r.rows.map((x) => [x.k, x.v, x.more]), [['title', 'Steuer', 0], ['n', '3', 0], ['ok', 'true', 0], ['x', '–', 0], ['o', '{"a":1}', 0]]);
  assert.equal(r.hiddenRows, 0); assert.equal(r.expandable, false);
  assert.deepEqual(valueRows('"plain"').rows, [{ k: '', v: 'plain', more: 0 }]);
  assert.deepEqual(valueRows('[1,2]').rows, [{ k: '', v: '[1,2]', more: 0 }]);
  assert.deepEqual(valueRows('not json').rows, [{ k: '', v: 'not json', more: 0 }]);
  assert.deepEqual(valueRows(null), { rows: [], hiddenRows: 0, expandable: false });
  const long = valueRows(JSON.stringify({ a: 'x'.repeat(5000) }));
  assert.equal(long.rows[0].v.length, MAX_VALUE); assert.equal(long.rows[0].more, 5000 - MAX_VALUE); assert.equal(long.expandable, true);
  const full = valueRows(JSON.stringify({ a: 'x'.repeat(5000) }), true);
  assert.equal(full.rows[0].v.length, 5000); assert.equal(full.rows[0].more, 0); assert.equal(full.expandable, true);       // "show less" stays offered
  // padding in front of a payload does not move it out of the shown part
  const padded = valueRows(JSON.stringify({ cmd: 'ok' + ' '.repeat(3000) + 'rm -rf /' }));
  assert.equal(padded.rows[0].v, 'ok rm -rf /'); assert.equal(padded.rows[0].more, 0);
  // a long key is cut with a mark and found again in full
  assert.equal(valueRows(JSON.stringify({ ['k'.repeat(80)]: 1 })).rows[0].k, 'k'.repeat(60) + '\u2026'); assert.equal(valueRows(JSON.stringify({ ['k'.repeat(80)]: 1 })).expandable, true);
  assert.equal(valueRows(JSON.stringify({ ['k'.repeat(80)]: 1 }), true).rows[0].k, 'k'.repeat(80));
  const obj = Object.fromEntries(Array.from({ length: MAX_ROWS + 5 }, (_, i) => ['k' + i, i]));
  const many = valueRows(JSON.stringify(obj));
  assert.equal(many.rows.length, MAX_ROWS); assert.equal(many.hiddenRows, 5); assert.equal(many.expandable, true);
  const all = valueRows(JSON.stringify(obj), true);
  assert.equal(all.rows.length, MAX_ROWS + 5); assert.equal(all.hiddenRows, 0);
  assert.equal(valueRows('{"t":"<img src=x onerror=alert(1)>"}').rows[0].v, '<img src=x onerror=alert(1)>');        // the page sets it with textContent
  assert.equal(valueRows(JSON.stringify({ t: 'a\u202eb\u200bc' })).rows[0].v, 'abc');                               // no hidden reordering
  assert.ok(MAX_TEXT >= 100);
});

test('the tag: gone before dangerous before waiting; closed states have their own', () => {
  assert.equal(badgeOf({ state: 'waiting', gone: true, danger: 'dangerous' }).cls, 'gone');
  assert.equal(badgeOf({ state: 'waiting', gone: false, danger: 'dangerous' }).cls, 'danger');
  assert.equal(badgeOf({ state: 'waiting', danger: 'routine' }).cls, 'wait');
  assert.equal(badgeOf({ state: 'approved' }).key, 'ap.b.allowed'); assert.equal(badgeOf({ state: 'used' }).key, 'ap.b.allowed');
  for (const [s, cls] of [['done', 'ok'], ['failed', 'fail'], ['denied', 'no'], ['expired', 'no'], ['cancelled', 'no']]) assert.equal(badgeOf({ state: s }).cls, cls, s);
  assert.ok(canDecide({ state: 'waiting' })); assert.ok(!canDecide({ state: 'approved' })); assert.ok(isOpen({ state: 'used' })); assert.ok(!isOpen({ state: 'done' }));
});

test('how long ago, the day split, and the address of a request', () => {
  const now = Date.parse('2026-12-03T10:00:00Z');
  assert.deepEqual(ago('2026-12-03T09:59:48Z', now), { unit: 's', n: 12 });
  assert.deepEqual(ago('2026-12-03T09:58:50Z', now), { unit: 'm', n: 1 });
  assert.deepEqual(ago('2026-12-03T07:00:00Z', now), { unit: 'h', n: 3 });
  assert.deepEqual(ago('2026-12-01T10:00:00Z', now), { unit: 'd', n: 2 });
  assert.deepEqual(ago('2026-12-03T10:00:05Z', now), { unit: 's', n: 1 });          // a clock a little ahead never shows a negative time
  const day = new Date(2026, 11, 3, 12), a = { id: 1, createdAt: new Date(2026, 11, 3, 7).toISOString() }, b = { id: 2, createdAt: new Date(2026, 11, 2, 23).toISOString() }, c = { id: 3, createdAt: new Date(2026, 11, 2, 1).toISOString(), decidedAt: new Date(2026, 11, 3, 9).toISOString() };
  const { today, earlier } = splitDays([a, b, c], day);
  assert.deepEqual(today.map((x) => x.id), [1, 3]); assert.deepEqual(earlier.map((x) => x.id), [2]);
  assert.deepEqual(parseHash(''), { view: 'list' }); assert.deepEqual(parseHash('#rights'), { view: 'rights' });
  assert.deepEqual(parseHash('#' + ID.toUpperCase()), { view: 'list', open: ID }); assert.deepEqual(parseHash('#../../x'), { view: 'list' });
});

test('the result card: Allow on a gone request says it runs anyway; Deny tells the agent', () => {
  assert.deepEqual(resultKeys(false, {}), { title: 'ap.res.deniedTitle', text: 'ap.res.deniedText', ok: false });
  assert.equal(resultKeys(true, { gone: false }).text, 'ap.res.allowedText');
  assert.equal(resultKeys(true, { gone: true }).text, 'ap.res.allowedGone');
});

test('levels per app: every app the person may set, none when the agent has no entry or a strange one', () => {
  const rows = levelRows({ apps: [{ link: 'a', level: 'propose' }, { link: 'b', level: 'critical' }] }, [{ id: 'a', name: 'Todo' }, { id: 'b', name: 'Docs' }, { id: 'c', name: 'Money' }]);
  assert.deepEqual(rows.map((r) => [r.name, r.level]), [['Todo', 'propose'], ['Docs', 'none'], ['Money', 'none']]);
  assert.deepEqual(levelRows(null, null), []);
});

test('a row of the bell: "<Client> asks" with "<tool title> in <app>", opens the request', () => {
  let opened = null;
  const e = bellEntry({ id: ID, client: 'Claude Code', app: 'Todo', tool: 'save_item', title: 'Aufgabe hinzufügen', createdAt: '2026-12-03T10:00:00Z' }, { line: (t, a) => `${t} in ${a}`, review: 'Prüfen' }, (id) => { opened = id; });
  assert.equal(e.group, 'agents'); assert.equal(e.title, 'Claude Code'); assert.equal(e.text, 'Aufgabe hinzufügen in Todo'); assert.equal(e.at, Date.parse('2026-12-03T10:00:00Z')); assert.equal(e.read, false);
  assert.equal(e.remote, undefined);                         // no number at the server: "done" is a decision, not a click on the bell
  e.action.run(); assert.equal(opened, ID); assert.equal(e.action.label, 'Prüfen');
});

test('the push text: "<Client> fragt", "<tool> in <app>", Prüfen and Ablehnen; many waiting go to the list; nothing but names and codes is read', () => {
  const ctx = vm.createContext({});
  vm.runInContext(readFileSync(join(root, 'sw-push.js'), 'utf8'), ctx);
  const one = vm.runInContext(`describePush({ v: 1, ask: { a: 'Todo', c: 'Claude Code', t: 'save_item', id: '${ID}', n: 1 } }, 'de')`, ctx);
  assert.equal(one.title, 'Claude Code fragt'); assert.equal(one.body, 'Save item in Todo'); assert.equal(one.url, `/approvals.html#${ID}`); assert.equal(one.ask, ID);
  assert.deepEqual([...one.actions].map((a) => a.title), ['Prüfen', 'Ablehnen']); assert.deepEqual([...one.ids], []);
  const en = vm.runInContext(`describePush({ v: 1, ask: { a: 'Todo', c: 'Claude Code', t: 'save_item', id: '${ID}', n: 1 } }, 'en-GB')`, ctx);
  assert.equal(en.title, 'Claude Code asks'); assert.deepEqual([...en.actions].map((a) => a.title), ['Review', 'Deny']);
  const many = vm.runInContext(`describePush({ v: 1, ask: { a: 'Todo', c: 'Claude Code', t: 'save_item', id: '${ID}', n: 3 } }, 'de')`, ctx);
  assert.equal(many.title, '3 Anfragen warten'); assert.equal(many.url, '/approvals.html'); assert.equal(many.ask, ''); assert.deepEqual([...many.actions].map((a) => a.title), ['Prüfen']);
  const bad = vm.runInContext(`describePush({ v: 1, ask: { a: 'A\\u0000', c: 'C', t: 'x', id: '../x', n: 1 } }, 'de')`, ctx);
  assert.equal(bad.url, '/approvals.html'); assert.equal(bad.ask, '');                           // a malformed id never builds an address or a deny call
  // the words are the page's words, and the tool's name in words is the same rule as on the page
  const TX = vm.runInContext('PUSH_TEXT', ctx);
  assert.equal(TX.de.ask.check, DE['ap.bell.review']); assert.equal(TX.en.ask.check, EN['ap.bell.review']);
  for (const n of ['save_item', 'setItemDone', 'a.b-c', 'delete_folder']) assert.equal(vm.runInContext(`humanTool(${JSON.stringify(n)})`, ctx), humanTool(n));
});

test('the push text strips zero-width and bidi marks and white space runs, same list as the page', () => {
  const ctx = vm.createContext({});
  vm.runInContext(readFileSync(join(root, 'sw-push.js'), 'utf8'), ctx);
  const marks = '\u00ad\u200b\u200c\u200d\u200e\u200f\ufeff\u202a\u202b\u202c\u202d\u202e\u2066\u2067\u2068\u2069';
  const m = vm.runInContext(`describePush({ v: 1, ask: { a: 'To${marks}do', c: 'Claude${marks}   Code', t: 'save${marks}_item', id: '${ID}', n: 1 } }, 'de')`, ctx);
  assert.equal(m.title, 'Claude Code fragt'); assert.equal(m.body, 'Save item in Todo');
  const app = vm.runInContext(`describePush({ v: 1, app: { t: 'Hal${marks}lo\u2028 \u2029 Welt', b: 'x', u: 'https://example.com/' } }, 'de')`, ctx);
  assert.equal(app.title, 'Hallo Welt');
  const src = readFileSync(join(root, 'approvals-logic.js'), 'utf8'), push = readFileSync(join(root, 'sw-push.js'), 'utf8');
  const list = (t) => /const INVISIBLE = (\/\[.*?\]\/g)/.exec(t)[1];
  assert.equal(list(src), list(push));
});

test('the worker denies only through its own route with the page header, and falls back to opening the page', () => {
  const sw = readFileSync(join(root, 'sw-push.js'), 'utf8');
  assert.match(sw, /\/api\/mcp\/approvals\/\$\{data\.ask\}\/deny/);
  assert.doesNotMatch(sw, /approve/);                           // Allow is never one tap on a notification
});

test('the page links the kit and the kit only on its own; the rest of JulOS does not', () => {
  const page = readFileSync(join(root, 'approvals.html'), 'utf8');
  assert.match(page, /kit\/tokens\.css/); assert.match(page, /kit\/kit\.css/);
  for (const f of ['index.html', 'popout.html', 'offline.html']) assert.doesNotMatch(readFileSync(join(root, f), 'utf8'), /kit\/(tokens|kit)\.css/, f);
});

test('the page: no silent swap of an open sheet, a pending decision stops when the sheet closes, the raw tool name stands beside the title', () => {
  const js = readFileSync(join(root, 'approvals.js'), 'utf8');
  assert.match(js, /if \(sheet\.open \|\| step\.open\) \{ if \(next\.open/);          // a new address while a sheet is open only offers the other request
  assert.match(js, /const mine = sheetGen, gone = \(\) => mine !== sheetGen/);             // decide stops after Esc
  assert.match(js, /if \(gone\(\)\) return;\n\s+try \{/);                              // ... and before the approve is sent
  assert.match(js, /id: 'apAsk', text: askTitle\(a\) \}\),\n\s+h\('div', \{ class: 'tool' \}, h\('span', \{ class: 'mono', text: clip\(a\.tool, 80\) \}\)/);    // title, then the raw tool name
  assert.match(js, /class: 'rm mono', text: clip\(a\.tool, 64\)/);                         // and in every row of the list
});
