// The keys of a row of the AI list that lead into the app ("KI erlauben", "Öffnen"): when the person is back on this page, the row asks its app again. Without this script the row has a key "Nochmal".
let asked = null;

document.addEventListener('click', (e) => {
  const box = e.target instanceof Element && e.target.closest('[data-ai-ask]');
  if (box && e.target.closest('a[href]')) asked = box.querySelector('[data-ai-back] form');
}, true);

const back = () => {
  if (!asked?.isConnected || document.hidden) return;
  const form = asked;
  asked = null;
  form.requestSubmit();
};

window.addEventListener('focus', back);
document.addEventListener('visibilitychange', back);
