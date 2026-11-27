import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pickShell, tabletCapable, normalizeTabletPref } from '../../src/JulOS.Frontend/wwwroot/shell-pick.js';

const mouse = { fine: true, coarse: false }, touch = { fine: false, coarse: true };

test('pickShell: Maus und breit = Desktop, Touch und breit = Tablet, schmal = Handy', () => {
  assert.equal(pickShell({ width: 1300, ...mouse }), 'desktop');
  assert.equal(pickShell({ width: 1180, ...touch }), 'tablet');
  assert.equal(pickShell({ width: 1000, ...touch }), 'tablet');
  assert.equal(pickShell({ width: 999, ...touch }), 'phone');       // Tablet hochkant unter 1000 px
  assert.equal(pickShell({ width: 412, ...touch }), 'phone');
  assert.equal(pickShell({ width: 999, ...mouse }), 'phone');
  assert.equal(pickShell({ width: 1400, fine: true, coarse: true }), 'desktop');   // Laptop mit Touchscreen
  assert.equal(pickShell({ width: 1400, fine: false, coarse: false }), 'phone');  // kein Zeiger bekannt
});

test('pickShell: die Wahl "Handy-Ansicht" gilt nur fuer das Tablet', () => {
  assert.equal(pickShell({ width: 1180, ...touch, tabletPref: 'phone' }), 'phone');
  assert.equal(pickShell({ width: 1180, ...touch, tabletPref: 'desktop' }), 'tablet');
  assert.equal(pickShell({ width: 1300, ...mouse, tabletPref: 'phone' }), 'desktop');
});

test('pickShell: ?phone und ?desktop erzwingen, ?tablet spielt ein Tablet; die Breite bleibt Bedingung', () => {
  assert.equal(pickShell({ force: { phone: true }, width: 1300, ...mouse }), 'phone');
  assert.equal(pickShell({ force: { desktop: true }, width: 1300, fine: false, coarse: false }), 'desktop');
  assert.equal(pickShell({ force: { desktop: true }, width: 1180, ...touch, tabletPref: 'phone' }), 'tablet');
  assert.equal(pickShell({ force: { desktop: true }, width: 900, ...mouse }), 'phone');
  assert.equal(pickShell({ force: { tablet: true }, width: 1300, ...mouse }), 'tablet');
  assert.equal(pickShell({ force: { tablet: true }, width: 800, ...mouse }), 'phone');
  assert.equal(pickShell({ force: { tablet: true }, width: 1300, ...mouse, tabletPref: 'phone' }), 'phone');   // ?tablet ist ein Tablet: die Wahl gilt
});

test('tabletCapable und normalizeTabletPref', () => {
  assert.equal(tabletCapable({ ...touch, screenMax: 1180 }), true);
  assert.equal(tabletCapable({ ...touch, screenMax: 915 }), false);     // Handy quer
  assert.equal(tabletCapable({ ...mouse, screenMax: 1920 }), false);
  assert.equal(normalizeTabletPref('phone'), 'phone');
  assert.equal(normalizeTabletPref('x'), 'desktop');
  assert.equal(normalizeTabletPref(null), 'desktop');
});
