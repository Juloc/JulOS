// The order of the phone's Back (decision 851), as one pure function so it is tested alone (tests/Base.Tests/js/phone-back.test.mjs); Switch.js asks it and does what it answers. One press of Back is ONE step:
//   1. 'panel'  a sheet, the notices, the drawer, a folder or a menu is open: it closes;
//   2. 'edit'   the home screen is being edited: the editing ends;
//   3. 'cards'  the open apps (recents) show: they close and the screen before them is back;
//   4. 'page'   an app is in front and the Back button was pressed: the app steps back one page (the browser's history walks the frame back first);
//   5. 'home'   an app is in front and has no page to go back to (or the browser's own Back has brought us here): the home screen shows, the app stays open;
//   6. 'none'   the home screen: nothing to do.
// `page` is true only for the button: the browser's own Back lands here after the frame has used up its pages, so the page step is already done.
export function backStep({ panels = 0, editing = false, mode = '', page = false } = {}) {
  if (panels > 0) return 'panel';
  if (editing) return 'edit';
  if (mode === 'sw-cards' || mode === 'sw-over') return 'cards';
  if (mode === 'sw-app') return page ? 'page' : 'home';
  return 'none';
}
