/* =====================================================================
 * Suche des Launchers (docs/SHELL-UMBAU.md, Punkt 5): reine Rangfolge ohne DOM, damit Desktop und spaeter das Handy dieselbe Datei nutzen.
 * Alles, was gesucht wird, ist schon in der Seite geladen (Fenster, Programme, Verbindungen, Hosts, Dienste, Einstellungen): kein Aufruf an den Server.
 *
 * Eintrag: { group, label, keys?: [Text, ...], ... }  (weitere Felder gehoeren dem Aufrufer, zum Beispiel was ein Klick tut)
 * Rang: Anfang des Namens vor Wortanfang vor irgendwo darin; Gross und Klein und Akzente zaehlen nicht. Ein Treffer im Namen schlaegt
 * denselben Treffer in den Stichworten. Je Gruppe hoechstens 6 Treffer, die Gruppen in fester Reihenfolge.
 * Getestet in tests/frontend/search.test.mjs.
 * ===================================================================== */

/** Reihenfolge der Gruppen in der Liste */
export const SEARCH_GROUPS = ['windows', 'programs', 'connections', 'hosts', 'services', 'settings'];
export const PER_GROUP = 6;

/** Zum Vergleichen: klein, ohne Akzente (ä = a, é = e), ß = ss, Leerraum zusammengefasst */
export function fold(s) {
  return String(s == null ? '' : s).normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/ß/g, 'ss').replace(/\s+/g, ' ').trim();
}

/** 3 = Anfang, 2 = Wortanfang, 1 = irgendwo, 0 = nicht enthalten (beide Texte schon gefaltet) */
export function tier(text, q) {
  if (!q || !text) return 0;
  if (text.startsWith(q)) return 3;
  let i = text.indexOf(q);
  if (i < 0) return 0;
  for (; i >= 0; i = text.indexOf(q, i + 1)) if (!/[a-z0-9]/.test(text[i - 1])) return 2;
  return 1;
}

/** Punkte eines Eintrags fuer die Anfrage q (gefaltet): Stufe im Namen zaehlt doppelt plus eins, in den Stichworten nur doppelt; 0 = kein Treffer */
export function score(item, q) {
  const inLabel = tier(fold(item.label), q);
  let inKeys = 0;
  for (const k of item.keys || []) { inKeys = Math.max(inKeys, tier(fold(k), q)); if (inKeys === 3) break; }
  return Math.max(inLabel ? inLabel * 2 + 1 : 0, inKeys * 2);
}

/**
 * Sucht in items. Ergebnis: [{ group, hits: [Eintrag, ...] }] nur mit Gruppen, die Treffer haben, in der Reihenfolge von SEARCH_GROUPS.
 * Innerhalb einer Gruppe nach Punkten, bei Gleichstand in der gegebenen Reihenfolge (stabil).
 */
export function search(query, items, perGroup = PER_GROUP) {
  const q = fold(query);
  if (!q) return [];
  const by = new Map(SEARCH_GROUPS.map((g) => [g, []]));
  (items || []).forEach((it, i) => {
    const list = by.get(it && it.group); if (!list) return;
    const s = score(it, q);
    if (s) list.push({ it, s, i });
  });
  const out = [];
  for (const g of SEARCH_GROUPS) {
    const list = by.get(g).sort((a, b) => b.s - a.s || a.i - b.i).slice(0, perGroup).map((x) => x.it);
    if (list.length) out.push({ group: g, hits: list });
  }
  return out;
}

/** Die Treffer aller Gruppen in Anzeigereihenfolge: die Pfeiltasten laufen ueber die Grenzen der Gruppen hinweg */
export const flatten = (groups) => groups.flatMap((g) => g.hits);

/** Naechste Auswahl mit Pfeil hoch (-1) oder runter (+1): bleibt am Ende stehen (kein Umlauf), ohne Treffer 0 */
export function moveSelection(index, delta, total) {
  if (!(total > 0)) return 0;
  return Math.min(total - 1, Math.max(0, (index | 0) + delta));
}

/**
 * Statischer Index der Einstellungen: eine Zeile je Einstellung (settings.js GROUPS, nur die dieser Oberflaeche), gefunden ueber die Beschriftung
 * in jeder Sprache, den Titel der Gruppe und die Stichworte der Zeile (kw, deutsch und englisch). dicts: { de, en } (Schluessel -> Text), t: Text in der gewaehlten Sprache.
 * rowsOf(group): die Zeilen, die diese Oberflaeche zeigt (settings.js rowsFor mit Touch und Tablet); ohne nur nach only.
 */
export function settingsEntries(groups, platform, dicts, t, rowsOf = (g) => (g.rows || []).filter((r) => !r.only || r.only === platform)) {
  const all = (key) => Object.values(dicts || {}).map((d) => d && d[key]).filter(Boolean);
  const out = [];
  for (const g of groups || []) {
    for (const r of rowsOf(g)) {
      out.push({ group: 'settings', id: r.id, area: g.id, label: t(r.label), sub: t(g.title),
        keys: [...all(r.label), ...all(g.title), ...String(r.kw || '').split(/\s+/).filter(Boolean)] });
    }
  }
  return out;
}
