/* =====================================================================
 * Kacheln in CSS aus einem weissen Zeichen und einem Ton (docs/ICONS.md, Punkt 23): jedes Symbol ist ein weisses Zeichen mit Alpha (icons/sym/<gruppe>/<schluessel>.webp, 128 px),
 * die Kachel (Verlauf aus dem Ton, die weiche Welle, der Schatten) zeichnet icons.css; sie passt sich so dem hellen und dunklen Thema an. Der Ton ist der tiefe Grundton des
 * Symbols. Ein neues Symbol: das weisse Zeichen als WebP in den Ordner legen, den Ton hier eintragen, die Schluessel-Liste der Gruppe ergaenzen (die Tests pruefen, dass beides zusammenpasst).
 * ===================================================================== */
export const SYM_TONES = {
  app: {
    apps: '#fc26fc', caddy: '#24ffb4', claude: '#ff7c28', codex: '#72b4a1', connections: '#5927fe', ddns: '#289eff', docker: '#3a28ff',
    files: '#ffa123', hosts: '#19f3f6', launcher: '#207aff', settings: '#5b67c5', system: '#ff287c', widgets: '#1efff5',
  },
  conn: {
    activity: '#ff2871', bolt: '#ffab23', cloud: '#28a5ff', code: '#72b4a1', containers: '#3a28ff', cpu: '#2844ff', database: '#07fed9',
    file: '#3184f5', folder: '#ffa123', globe: '#1fffaf', grid: '#207aff', home: '#1a8fff', key: '#feb30f', laptop: '#288eff', layers: '#feaa22',
    linux: '#2cfb34', lock: '#427dd4', monitor: '#8528ff', nas: '#6474be', phone: '#7428ff', server: '#19f3f6', shield: '#4823ff',
    smarthome: '#21fdf3', spark: '#ff7c28', star: '#ff6b11', terminal: '#636fc1', vnc: '#2879ff', windows: '#289dff',
  },
  family: {
    ani: '#ff2890', arr: '#7728ff', caddy: '#24ffb4', calendar: '#4128ff', cook: '#ff7a28', drift: '#ff283f', drive: '#283eff', finance: '#24ff90',
    health: '#ff285f', home: '#1a66ee', life: '#ffbe1d', notes: '#2897ff', pages: '#28a2ff', pantry: '#88bc47', paper: '#4a73cb', photos: '#ff282c',
    piano: '#5d20e7', read: '#fea519', receipts: '#ff9728', renovate: '#ff5328', todo: '#16fed3', watch: '#ff6a24', wishlist: '#ff2866',
    worth: '#28ff80',
  },
};

/** Gibt es zu Gruppe und Schluessel ein Symbol? */
export const hasSym = (group, key) => !!(SYM_TONES[group] && Object.hasOwn(SYM_TONES[group], key));
/** Der Ton des Symbols (#rrggbb) */
export const symTone = (group, key) => (hasSym(group, key) ? SYM_TONES[group][key] : null);
/** Der style-Wert der Kachel: --tone und --sym (die Adresse des weissen Zeichens) */
export const symStyle = (group, key) => `--tone:${SYM_TONES[group][key]};--sym:url(/icons/sym/${group}/${key}.webp)`;
/**
 * Die Kachel als HTML: ein Element, das den Platz seines Elternelements fuellt (Breite und Hoehe 100 %); cls: zusaetzliche Klassen (zum Beispiel eine feste Groesse).
 * Ohne Symbol gibt es nichts zurueck: der Aufrufer nimmt dann die gezeichnete Kachel.
 */
export const symHtml = (group, key, cls = '') => (hasSym(group, key) ? `<span class="symt${cls ? ' ' + cls : ''}" style="${symStyle(group, key)}" aria-hidden="true"></span>` : '');
