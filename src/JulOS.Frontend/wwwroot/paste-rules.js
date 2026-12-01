// Strg+V wie beim Windows-Client: zwei kleine Entscheidungen ohne Oberflaeche (Tests: tests/frontend/paste-rules.test.js).
// Die Regeln stammen aus Matgate (Real-TTX/Matgate, MIT; AgentScreenPage.cs "remoteHas" und HtmlViews.cs "clipboardFileCopy"), hier neu geschrieben.

/**
 * Was liegt in der Zwischenablage des Geraets? { types, files, plain } wie vom paste-Ereignis (files: Liste mit name/type).
 *  'files': kopierte Dateien oder ein Bild allein (Bildschirmfoto); 'text': Text; 'none': nichts Brauchbares.
 * Excel, Word und Outlook legen neben den Zellen oder dem Text ein Bild davon ab, eine Webseite ihr Bild neben das HTML: das ist ein Text-Einfuegen und
 * bleibt eines. Dateien aus dem Dateimanager kommen allein oder mit ihren Namen als Text.
 */
export function classifyPaste({ types = [], files = [], plain = '' }) {
  const text = String(plain || '');
  if (files.length) {
    if (types.includes('text/html')) return text ? 'text' : 'files';        // "Bild kopieren" auf einer Webseite: html, Bild, kein Text
    if (text) {
      const names = new Set(files.map((f) => f.name));
      const lines = text.split('\n').map((l) => l.trim()).filter(Boolean);
      const onlyNames = lines.length > 0 && lines.every((l) => names.has(l.slice(Math.max(l.lastIndexOf('/'), l.lastIndexOf('\\')) + 1)));
      if (!onlyNames) return 'text';
    }
    return 'files';
  }
  return text ? 'text' : 'none';
}

const sameText = (a, b) => String(a).replace(/\r\n/g, '\n') === String(b).replace(/\r\n/g, '\n');

/**
 * Soll Strg+V nur die Taste druecken, weil die VM schon hat, was eingefuegt werden soll?
 * vm: was zuletzt in der VM kopiert wurde und noch dort liegt { kind: 'text'|'image'|'files', text, written, left } oder null
 *     (written: Text oder Bild ist inzwischen auch in der Zwischenablage des Geraets; left: die Seite hat seitdem den Fokus verloren)
 * local: { kind, plain } was das Geraet jetzt hat (classifyPaste und Text)
 * Hat die VM Dateien, ein Bild oder formatierten Text, darf der Text des Geraets sie nicht ueberschreiben: alles ginge verloren, was er nicht traegt.
 * Nach einem Fokusverlust kann auf dem Geraet etwas anderes kopiert worden sein: dann gilt das Geraet.
 */
export function vmHolds(vm, local) {
  if (!vm) return false;
  // Ein Bild aus der VM hat JulOS selbst in die Zwischenablage des Geraets geschrieben (written): was dort als Datei liegt, ist dieses Bild, nicht etwas Neues vom Geraet
  if (vm.kind === 'image' && vm.written && !vm.left) return true;
  if (vm.kind !== 'text') return !vm.left && local.kind !== 'files';
  if (local.kind === 'files') return false;
  if (local.kind === 'text' && sameText(local.plain, vm.text)) return true;
  return !vm.written && !vm.left;
}

/**
 * Drueckt sendToRemote die Einfuege-Taste schon selbst? Ein einzelnes Bild geht als Bild (sendImage) und wird bei eingeschaltetem "Foto sofort einfuegen" gleich mit
 * Strg+V eingefuegt; dann darf die Taste von Strg+V nicht noch einmal gedrueckt werden (das Bild stuende zweimal da).
 */
export function sendPastesItself(files, autoPaste) {
  if (!autoPaste || !files || files.length !== 1) return false;
  const f = files[0];
  return /^image\//.test(f.type || '') && !String(f.webkitRelativePath || '').includes('/');
}
