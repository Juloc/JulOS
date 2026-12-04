/* Eine App verbinden (/connect, docs/SCOPE-HUB.md Teil e). Die Seite wird vom Server gebaut; dieses Skript macht nur zwei Dinge: den Code des zweiten Faktors an den vorhandenen Weg
 * /api/auth/step-up schicken, und Verbinden oder Abbrechen an POST /connect schicken. Die Antwort nennt die Adresse der App, zu der der Browser dann geht (ein Formular koennte das
 * wegen form-action 'self' der CSP nicht). Nur eigene Adresse, kein Fremdcode. */
const msgEl = () => document.getElementById('msg');
// Meldungen der Seite selbst (ohne Antwort des Servers) in der Sprache der Seite
const wording = (f) => ((f && f.dataset.lang) === 'en' ? { error: 'Error ', down: 'Server not reachable.' } : { error: 'Fehler ', down: 'Server nicht erreichbar.' });

const step = document.getElementById('linkStepUp');
if (step) {
  step.addEventListener('submit', async (e) => {
    e.preventDefault();
    const button = step.querySelector('button[type=submit]'), msg = msgEl();
    button.disabled = true; msg.textContent = '';
    try {
      const r = await fetch('/api/auth/step-up', { method: 'POST', headers: { 'X-JulOS': '1', 'Content-Type': 'application/json' }, body: JSON.stringify({ code: step.code.value.replace(/\s+/g, '') }) });
      if (r.ok) { location.reload(); return; }
      let data = null; try { data = await r.json(); } catch { /* kein JSON */ }
      msg.textContent = (data && data.error) || wording(step).error + r.status;
      step.code.value = ''; button.disabled = false;
    } catch { msg.textContent = wording(step).down; button.disabled = false; }
  });
}

const form = document.getElementById('linkForm');
if (form) {
  const msg = msgEl();
  const send = async (action) => {
    const field = (n) => (form.elements[n] ? form.elements[n].value : undefined);
    const box = (n) => (form.elements[n] ? form.elements[n].checked : false);
    const num = (n) => { const v = (field(n) || '').trim(); return v === '' ? null : Number(v); };
    const body = {
      action, form_token: field('form_token'), app: field('app') || null, return: field('return'), want: field('want'), state: field('state'),
      code_challenge: field('code_challenge'), code_challenge_method: field('code_challenge_method'), newKey: field('newKey') === '1',
      signin_redirect: field('signin_redirect') || null, signin_post_logout: field('signin_post_logout') || null, signin_backchannel_logout: field('signin_backchannel_logout') || null, signin_roles: field('signin_roles') || null,
      ai: box('ai'), tools: box('tools'), notify: box('notify'), signIn: box('signin'), private: box('private'), replaceReturn: box('replace_return'), daily: num('daily'), monthly: num('monthly'),
    };
    form.querySelectorAll('button').forEach((b) => { b.disabled = true; });
    msg.textContent = '';
    try {
      const r = await fetch('/connect', { method: 'POST', headers: { 'X-JulOS': '1', 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      let data = null; try { data = await r.json(); } catch { /* kein JSON */ }
      if (r.ok && data && data.location) { location.assign(data.location); return; }
      msg.textContent = (data && data.error) || wording(form).error + r.status;
      // nach einer Ablehnung kommt ein frisches Zeichen der Seite mit: der naechste Versuch ist nicht "abgelaufen"
      if (data && data.form_token && form.elements.form_token) form.elements.form_token.value = data.form_token;
    } catch { msg.textContent = wording(form).down; }
    form.querySelectorAll('button').forEach((b) => { b.disabled = false; });
  };
  form.addEventListener('submit', (e) => { e.preventDefault(); send('link'); });
  form.querySelector('[data-action=deny]').addEventListener('click', () => send('deny'));
}

// Die Grenzen der KI gelten nur mit dem Haken KI: ohne ihn sind die Felder weg
if (form) {
  const ai = form.elements.ai, limits = document.getElementById('linkLimits');
  if (ai && limits) {
    const sync = () => { limits.hidden = !ai.checked; };
    ai.addEventListener('change', sync); sync();
  }
}

// Der Haken Meldungen braucht die Anmeldung ueber JulOS: sie wird mit angehakt (der Server erzwingt es auch)
if (form) {
  const notify = form.elements.notify, signin = form.elements.signin;
  if (notify && signin) {
    const sync = () => { if (notify.checked) signin.checked = true; };
    notify.addEventListener('change', sync); sync();
  }
}
