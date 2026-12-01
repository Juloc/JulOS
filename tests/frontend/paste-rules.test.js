import { test } from 'node:test';
import assert from 'node:assert/strict';
import { classifyPaste, vmHolds, sendPastesItself } from '../../src/JulOS.Frontend/wwwroot/paste-rules.js';

const png = { name: 'image.png', type: 'image/png' };

test('Excel: the picture of the cells next to their text is a text paste', () => {
  assert.equal(classifyPaste({ types: ['text/plain', 'text/html', 'Files'], files: [png], plain: 'a\tb' }), 'text');
});
test('a copied picture alone is a file paste, files with only their names as text too', () => {
  assert.equal(classifyPaste({ types: ['Files'], files: [png], plain: '' }), 'files');
  const f = [{ name: 'a.txt', type: 'text/plain' }, { name: 'b.txt', type: 'text/plain' }];
  assert.equal(classifyPaste({ types: ['text/plain', 'Files'], files: f, plain: 'a.txt\r\n/home/x/b.txt' }), 'files');
});
test('a picture with real text (no html) is a text paste, nothing at all is none', () => {
  assert.equal(classifyPaste({ types: ['text/plain', 'Files'], files: [png], plain: 'Hallo' }), 'text');
  assert.equal(classifyPaste({ types: [], files: [], plain: '' }), 'none');
});
test('copied in the VM and pasted there again: only the key, even when the device holds the same text', () => {
  const vm = { kind: 'text', text: 'abc\r\ndef', written: true, left: false };
  assert.equal(vmHolds(vm, { kind: 'text', plain: 'abc\ndef' }), true);
});
test('something else was copied on the device: the device wins', () => {
  const vm = { kind: 'text', text: 'abc', written: true, left: false };
  assert.equal(vmHolds(vm, { kind: 'text', plain: 'neu' }), false);
});
test('the VM text has not reached the device yet: only the key', () => {
  assert.equal(vmHolds({ kind: 'text', text: 'abc', written: false, left: false }, { kind: 'text', plain: 'alt' }), true);
  assert.equal(vmHolds({ kind: 'text', text: 'abc', written: false, left: true }, { kind: 'text', plain: 'alt' }), false);
});
test('files or a picture in the VM stay until the page lost the focus', () => {
  assert.equal(vmHolds({ kind: 'files', left: false }, { kind: 'text', plain: 'x' }), true);
  assert.equal(vmHolds({ kind: 'image', left: true }, { kind: 'text', plain: 'x' }), false);
  assert.equal(vmHolds({ kind: 'files', left: false }, { kind: 'files', plain: '' }), false);
  assert.equal(vmHolds(null, { kind: 'text', plain: 'x' }), false);
});

test('a single picture is pasted by the upload itself when auto paste is on, files and folders never', () => {
  const img = { type: 'image/png', name: 'image.png' };
  assert.equal(sendPastesItself([img], true), true);
  assert.equal(sendPastesItself([img], false), false);
  assert.equal(sendPastesItself([img, img], true), false);
  assert.equal(sendPastesItself([{ type: 'text/plain', name: 'a.txt' }], true), false);
  assert.equal(sendPastesItself([{ type: 'image/png', webkitRelativePath: 'dir/a.png' }], true), false);
});

test('"Copy image" on a web page (html, a picture, no text) is a file paste, not nothing', () => {
  assert.equal(classifyPaste({ types: ['text/html', 'Files'], files: [png], plain: '' }), 'files');
});
test('a picture copied in the VM that JulOS wrote to the device is the VM\'s own: only the key, but only that very picture', () => {
  const echo = { kind: 'image', written: true, left: false, sig: 'i:20x20:abc' };
  assert.equal(vmHolds(echo, { kind: 'files', plain: '', sig: 'i:20x20:abc' }), true);
  assert.equal(vmHolds(echo, { kind: 'files', plain: '', sig: 'i:20x20:new' }), false, 'a new picture on the device with the same focus (PrtSc, clipboard sync, another session) is uploaded');
  assert.equal(vmHolds(echo, { kind: 'files', plain: '' }), false, 'unknown picture: upload');
  assert.equal(vmHolds({ ...echo, sig: '' }, { kind: 'files', plain: '', sig: '' }), false, 'no signature kept: upload');
  assert.equal(vmHolds({ ...echo, left: true }, { kind: 'files', plain: '', sig: 'i:20x20:abc' }), false);          // Fokus war weg: das Geraet gilt
  assert.equal(vmHolds({ kind: 'image', written: false, left: false }, { kind: 'files', plain: '', sig: 'x' }), false);   // nie geschrieben: die Datei ist etwas anderes
  assert.equal(vmHolds(echo, { kind: 'text', plain: 'x' }), true, 'text on the device does not replace the VM picture');
});
