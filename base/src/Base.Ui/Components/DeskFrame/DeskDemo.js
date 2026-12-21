// <b-deskdemo>: a pretend remote host for the catalogue's demo desk (?remote=1), only for a look at the taskbar with a remote app. It tells the desk two remote sessions with windows (desk.setSession) and answers the asks the
// desk sends (the "desk-remote" event: activate, minimise, close) the way a real host would: it changes its own list and tells the desk again. Nothing here is used by an app.
class BDeskDemo extends HTMLElement {
  #desk = null;
  #sessions = {};

  connectedCallback() {
    this.#desk = this.closest('b-desk');
    try { this.#sessions = JSON.parse(this.dataset.sessions ?? '{}'); } catch { this.#sessions = {}; }      // the words are the server's (I18N-01)
    if (!this.#desk) return;
    this.#desk.addEventListener('desk-remote', this.#ask);
    queueMicrotask(() => { this.#tell(); this.#desk.activateRemote?.('office', '2'); });
  }

  disconnectedCallback() { this.#desk?.removeEventListener('desk-remote', this.#ask); }

  #tell() { for (const [id, s] of Object.entries(this.#sessions)) this.#desk.setSession?.(id, s.name, s.windows); }

  #ask = (e) => {
    const { action, session, id } = e.detail;
    const s = this.#sessions[session];
    const w = s?.windows.find((x) => x.id === id);
    if (!w) return;      // a stale ask: the host answers nothing
    if (action === 'close') s.windows = s.windows.filter((x) => x !== w);
    else if (action === 'minimise') w.min = true;
    else if (action === 'activate') { w.min = false; this.#tell(); this.#desk.activateRemote?.(session, id); return; }
    this.#tell();
  };
}

customElements.define('b-deskdemo', BDeskDemo);
