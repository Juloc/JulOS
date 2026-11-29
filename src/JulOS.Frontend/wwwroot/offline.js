/* Die Seite ohne Netz (offline.html): Texte in der gewaehlten Sprache, "Erneut versuchen" und von selbst weiter, sobald das Geraet wieder online ist */
import { t } from './i18n.js';  // relativ zur Datei, nicht zur Adresse der Seite

document.getElementById('offTitle').textContent = t('offline.title');
document.getElementById('offText').textContent = t('offline.text');
const retry = document.getElementById('offRetry');
retry.textContent = t('offline.retry');
// nicht die Seite offline.html neu laden, sondern die Adresse, die man oeffnen wollte (der Service Worker liefert offline.html nur statt ihrer)
const again = () => { retry.disabled = true; location.reload(); };
retry.addEventListener('click', again);
addEventListener('online', again);
