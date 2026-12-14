// <b-hubwindow> and <b-hubdone>: the sign-in through the hub in a window of its own for an INSTALLED app (decision 749, CODE-06).
// An installed app that leaves its address for the hub is kept in a browser frame by Android, even after the way back. So, only in an installed app and never in a frame:
// a press opens the hub's flow in a window of its own, whose way back ends on /sign-in/window; that page tells this window (a channel of this origin) and closes.
// This window then goes on to the next stop, signed in. Without script, in a browser tab and in a frame of a desk the form posts in place, as before.
const CHANNEL = 'base-hub-window';
const DONE = '/sign-in/window';
const installed = () => window.top === window
  && (['standalone', 'minimal-ui', 'fullscreen'].some((m) => matchMedia(`(display-mode: ${m})`).matches) || navigator.standalone === true);
const local = (p) => (typeof p === 'string' && p.startsWith('/') && !p.startsWith('//') && !p.startsWith('/\\') ? p : '/');

class BHubWindow extends HTMLElement {
  connectedCallback() {
    if (!installed()) return;
    const form = this.querySelector('form');
    if (!form) return;
    form.addEventListener('submit', (e) => {
      e.preventDefault();
      let field = form.querySelector('input[name="next"]');
      const next = local(field ? field.value : '/');
      if (!field) { field = document.createElement('input'); field.type = 'hidden'; field.name = 'next'; form.append(field); }
      field.value = DONE + '?next=' + encodeURIComponent(next);
      const name = 'base-hub-signin';
      // opened by script, so the page at its end may close it
      window.open('about:blank', name);
      form.target = name;
      form.submit();
      field.value = next;
      form.removeAttribute('target');
      let gone = false;
      const go = () => { if (!gone) { gone = true; location.assign(next); } };
      try { const ch = new BroadcastChannel(CHANNEL); ch.addEventListener('message', () => { ch.close(); go(); }); } catch { /* no channel: the person comes back by closing the window */ }
      // back in this window (the other one closed or was put away): look again, with the session if the sign-in is done
      const back = () => { if (document.visibilityState === 'visible') { document.removeEventListener('visibilitychange', back); go(); } };
      document.addEventListener('visibilitychange', back);
    });
  }
}

class BHubDone extends HTMLElement {
  connectedCallback() {
    try { const ch = new BroadcastChannel(CHANNEL); ch.postMessage(local(this.dataset.next)); ch.close(); } catch { /* the app's window looks again when the person comes back to it */ }
    // the browser closes only a window a script opened (the app's); any other stays, and the page's link goes on
    setTimeout(() => window.close(), 300);
  }
}

customElements.define('b-hubwindow', BHubWindow);
customElements.define('b-hubdone', BHubDone);
