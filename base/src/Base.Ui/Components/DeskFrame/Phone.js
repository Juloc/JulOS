// <b-phone class="p-bars">: the phone's status bar and navigation (decision 851). The server wrote both and they work without this (a tap on the status bar opens the notices by its popovertarget, Home is a link, Open apps a popover);
// this adds the pull down: a finger that starts on the status bar or on the head of the home screen and moves down opens the notices panel from the top. What Back, Home and Open apps do with the open programs is Switch.js's.

const PULL = 56;               // px a finger moves down before the panel opens
const PHONE = '(max-width: 599px)';

class BPhone extends HTMLElement {
  #start = null;
  #swallow = false;

  connectedCallback() {
    document.addEventListener('pointerdown', this.#down);
    document.addEventListener('click', this.#click, true);
  }

  disconnectedCallback() {
    document.removeEventListener('pointerdown', this.#down);
    document.removeEventListener('click', this.#click, true);
    this.#stop();
  }

  #down = (e) => {
    if (!matchMedia(PHONE).matches || this.#start || (e.pointerType === 'mouse' && e.button !== 0)) return;
    if (!(e.target instanceof Element) || !e.target.closest('.p-status, .launcher .l-top')) return;
    if (document.querySelector(':popover-open')) return;
    this.#start = { id: e.pointerId, x: e.clientX, y: e.clientY };
    addEventListener('pointermove', this.#move);
    addEventListener('pointerup', this.#stop);
    addEventListener('pointercancel', this.#stop);
  };

  #move = (e) => {
    const s = this.#start;
    if (!s || e.pointerId !== s.id) return;
    const dy = e.clientY - s.y;
    if (dy < PULL || dy < Math.abs(e.clientX - s.x)) return;
    this.#stop();
    this.#swallow = true;                                   // the click that ends the pull must not toggle the panel again
    setTimeout(() => { this.#swallow = false; }, 400);
    document.getElementById('d-notices')?.showPopover();
  };

  #stop = () => {
    this.#start = null;
    removeEventListener('pointermove', this.#move);
    removeEventListener('pointerup', this.#stop);
    removeEventListener('pointercancel', this.#stop);
  };

  #click = (e) => {
    if (this.#swallow && e.target instanceof Element && e.target.closest('.p-status')) { e.preventDefault(); e.stopPropagation(); }
  };
}

customElements.define('b-phone', BPhone);
