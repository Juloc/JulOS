// Several accounts on one browser (decision 1156): a page of an account that left must not stay open, and what it kept in this browser is not the next one's.
// The switch itself clears the browser (Clear-Site-Data); this catches the other tabs, and a browser that ignores the header (plain http).
const key = document.querySelector('a[data-account]');
if (key) {
  const me = key.dataset.account;
  try {
    const last = localStorage.getItem('base.account');
    if (last && last !== me) { localStorage.clear(); sessionStorage.clear(); }
    localStorage.setItem('base.account', me);
  } catch { /* storage is off: nothing is kept */ }
  if (typeof BroadcastChannel !== 'undefined') {
    const channel = new BroadcastChannel('base.account');
    channel.addEventListener('message', (e) => { if (e.data !== me) location.replace('/'); });
    channel.postMessage(me);
  }
}
