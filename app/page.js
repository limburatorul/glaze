// Runs in youtube.com once per document, as it is created: before YouTube's own scripts and before
// there is any <html> to add to (the app registers it).
// Everything is built with DOM calls, not innerHTML: YouTube enforces Trusted Types.
(() => {
  if (window.__glaze) return;
  const post = msg => window.chrome.webview.postMessage(msg);

  // Constructed sheets, which need no <html> and come after the page's own CSS: the fixed look (style.css),
  // the part the settings rewrite, and the wallpaper.
  const base = new CSSStyleSheet(), options = new CSSStyleSheet(), wall = new CSSStyleSheet();
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, base, options, wall];

  // The wallpaper, blurred once here rather than by the GPU on every frame (a `filter` on html::after).
  // Drawn at the image's size, so the blur is scaled by how much `cover` stretches it on screen.
  // ponytail: scaled for the window size at the time; a resize leaves the blur a little off until the next change.
  // A picture blurred by 40 px needs few pixels: it is drawn small enough for the blur to be 4 px there and CSS
  // stretches it back, which is many times less work than blurring every pixel of a 4K image.
  let wallBlob = null, wallCall = 0;
  const background = async (url, blur) => {
    const call = ++wallCall;
    let src = url;
    // An image the browser can't read gets shown as it is, unblurred.
    if (url && blur > 0) try {
      const img = new Image();
      img.crossOrigin = 'anonymous'; // the app allows youtube.com to read it, so the canvas can be saved
      img.src = url;
      await img.decode();
      if (call !== wallCall) return; // the slider moved on while the image was read
      const cover = Math.max(innerWidth / img.naturalWidth, innerHeight / img.naturalHeight);
      const small = Math.min(1, 4 * cover / blur);
      const canvas = new OffscreenCanvas(Math.ceil(img.naturalWidth * small), Math.ceil(img.naturalHeight * small));
      const ctx = canvas.getContext('2d');
      ctx.filter = `blur(${blur / cover * small}px)`;
      ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
      // Stretched, JPEG's squares would show: the small one is kept exact.
      src = URL.createObjectURL(await canvas.convertToBlob(small < 1 ? { type: 'image/png' } : { type: 'image/jpeg', quality: 0.9 }));
    } catch { src = url; }
    // A later call (a slider being dragged) got there first: this one is dropped.
    if (call !== wallCall) { if (src !== url) URL.revokeObjectURL(src); return; }
    if (wallBlob) URL.revokeObjectURL(wallBlob);
    wallBlob = src !== url ? src : null;
    wall.replaceSync(src ? `html::after { background-image: url("${src}"); }` : '');
  };

  // Blurred copy of the video behind it, filling the letterbox. A 32x18 canvas redrawn at
  // 10fps is enough once it's blurred; CSS stretches it (see #yp-ambient in style.css).
  const c = document.createElement('canvas');
  c.id = 'yp-ambient'; c.width = 32; c.height = 18;
  const ctx = c.getContext('2d');
  // Not while the window is minimised, and not again for a frame already drawn (a paused video).
  let onScreen = true, drawn = -1;
  setInterval(() => {
    if (!onScreen || document.hidden) return;
    const host = document.querySelector('ytd-watch-flexy #full-bleed-container');
    const v = host && host.querySelector('video');
    if (!v) return;
    if (c.parentNode !== host) { host.prepend(c); drawn = -1; }
    if (!c.offsetWidth) { drawn = -1; return; }
    if (v.readyState < 2 || v.currentTime === drawn) return;
    ctx.drawImage(v, 0, 0, c.width, c.height);
    drawn = v.currentTime;
  }, 100);

  const svg = d => {
    const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    s.setAttribute('viewBox', '0 0 24 24');
    const p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    p.setAttribute('d', d);
    s.append(p);
    return s;
  };

  // Settings button at the end of YouTube's top bar. Re-added if YouTube re-renders it.
  const gear = 'M19.14 12.94c.04-.3.06-.61.06-.94s-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.49.49 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.48.48 0 0 0-.48-.41h-3.84a.48.48 0 0 0-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96a.49.49 0 0 0-.59.22L2.74 8.87a.48.48 0 0 0 .12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32a.48.48 0 0 0-.12-.61l-2.01-1.58zM12 15.6a3.6 3.6 0 1 1 0-7.2 3.6 3.6 0 0 1 0 7.2z';
  // Buy me a pizza goes in just before it; the app opens the page in the user's browser.
  const pizza = document.createElement('button');
  pizza.id = 'yp-pizza'; pizza.textContent = '\u{1F355} Buy me a pizza';
  window.__glazeTip(pizza, 'Optional. It goes toward code signing and a Steam listing.'); pizza.setAttribute('aria-label', 'Buy me a pizza');
  pizza.onclick = () => post({ type: 'pizza' });
  const addGear = () => {
    const end = document.querySelector('ytd-masthead #end');
    if (!end || document.getElementById('yp-settings')) return;
    const b = document.createElement('button');
    b.id = 'yp-settings'; window.__glazeTip(b, 'Settings'); b.setAttribute('aria-label', 'Settings');
    b.append(svg(gear));
    b.onclick = () => post({ type: 'openSettings' });
    end.append(pizza, b);
  };
  // History, Playlists and Watch later in the narrow side menu under You, instead of behind its flyout.
  // Plain links (a full page load), kept after YouTube's own entries and re-added if it re-renders them.
  const mini = [
    ['/feed/history', 'History', 'M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z'],
    ['/feed/playlists', 'Playlists', 'M3 10h11v2H3zm0-4h11v2H3zm0 8h7v2H3zm13-1v8l6-4z'],
    ['/playlist?list=WL', 'Watch later', 'M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-3.58 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z'],
  ].map(([href, name, d]) => {
    const a = document.createElement('a');
    a.className = 'yp-mini'; a.href = href; window.__glazeTip(a, name);
    const t = document.createElement('span');
    t.textContent = name;
    a.append(svg(d), t);
    return a;
  });
  const addMini = () => {
    const items = document.querySelector('ytd-mini-guide-renderer #items');
    if (items && mini[0].previousElementSibling !== items) items.after(...mini);
  };
  const iconButton = (id, label, d, onClick) => {
    const b = document.createElement('button');
    b.id = id; b.className = 'yp-icon'; window.__glazeTip(b, label); b.setAttribute('aria-label', label);
    b.append(svg(d));
    b.onclick = onClick;
    return b;
  };

  // Back before YouTube's menu button (not every mouse has a back button). Greyed out with nowhere to go.
  const back = iconButton('yp-back', 'Back', 'M20 11H7.83l5.59-5.59L12 4l-8 8 8 8 1.41-1.41L7.83 13H20v-2z', () => history.back());
  const canGoBack = () => { back.disabled = window.navigation ? !navigation.canGoBack : false; };
  if (window.navigation) navigation.addEventListener('currententrychange', canGoBack);
  const addBack = () => {
    const menu = document.querySelector('ytd-masthead #start #guide-button');
    if (menu && back.nextElementSibling !== menu) menu.before(back);
    canGoBack();
  };

  // Share and Save on a video while its title block (where YouTube keeps them) is hidden: they press YouTube's
  // own buttons, which work hidden. Found by place (Share) and by icon (Save's bookmark), not by label, so
  // they work in every language. Shown only when there is a button to press.
  const metaButton = which => {
    const meta = document.querySelector('ytd-watch-metadata');
    if (location.pathname !== '/watch' || !meta || meta.offsetParent) return null;
    if (which === 'share') return meta.querySelector('#top-level-buttons-computed yt-button-view-model button');
    return [...meta.querySelectorAll('#actions button')].find(b => b.querySelector('path[d^="M19 2H5a2 2 0 00-2 2v16.8"]')) || null;
  };
  const share = iconButton('yp-share', 'Share', 'M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11c.54.5 1.25.81 2.04.81 1.66 0 3-1.34 3-3s-1.34-3-3-3-3 1.34-3 3c0 .24.04.47.09.7L8.04 9.81C7.5 9.31 6.79 9 6 9c-1.66 0-3 1.34-3 3s1.34 3 3 3c.79 0 1.5-.31 2.04-.81l7.12 4.16c-.05.21-.08.43-.08.65 0 1.61 1.31 2.92 2.92 2.92s2.92-1.31 2.92-2.92-1.31-2.92-2.92-2.92z',
    () => metaButton('share')?.click());
  const save = iconButton('yp-save', 'Save to playlist', 'M14 10H3v2h11v-2zm0-4H3v2h11V6zm4 8v-4h-2v4h-4v2h4v4h2v-4h4v-2h-4zM3 16h7v-2H3v2z',
    () => metaButton('save')?.click());
  const addVideoButtons = () => {
    if (!pizza.parentElement) return;
    if (share.nextElementSibling !== save || save.nextElementSibling !== pizza) pizza.before(share, save);
    share.hidden = !metaButton('share');
    save.hidden = !metaButton('save');
  };

  // A downloaded update (the app says which version): a button before the others until it is installed.
  const update = document.createElement('button');
  update.id = 'yp-update';
  update.onclick = () => post({ type: 'showUpdate' });
  let waiting = null, trouble = null;
  const addUpdate = () => {
    if (!waiting) { update.remove(); return; }
    const first = share.parentElement ? share : pizza;
    if (first.parentElement && !update.parentElement) first.before(update);
  };

  const addAll = () => { addGear(); addMini(); addBack(); addVideoButtons(); addUpdate(); };
  document.addEventListener('DOMContentLoaded', addAll, { once: true });
  setInterval(addAll, 1000);

  // The pizza pulses twice 3 s after the page opens, then every 10 s, so it gets seen. Not while the window
  // is minimised (the app says so through __glaze.shown), under the pointer, or with Windows' animation
  // effects off (prefers-reduced-motion).
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const ease = 'cubic-bezier(0.23, 1, 0.32, 1)', rest = '#D63A3A', peak = '#F25555';
  let nudge;
  const schedule = delay => {
    clearTimeout(nudge);
    nudge = setTimeout(() => {
      if (!calm.matches && !pizza.matches(':hover')) pizza.animate([
        { transform: 'scale(1)', background: rest, easing: ease },
        { transform: 'scale(1.06)', background: peak, easing: ease },
        { transform: 'scale(1)', background: rest, easing: ease },
        { transform: 'scale(1.03)', background: peak, easing: ease },
        { transform: 'scale(1)', background: rest },
      ], 700);
      schedule(10000);
    }, delay);
  };
  schedule(3000);

  // Ctrl+P is caught here rather than by the app: picture-in-picture needs a real key press.
  document.addEventListener('keydown', e => {
    if (!e.ctrlKey || e.shiftKey || e.altKey || e.key.toLowerCase() !== 'p') return;
    e.preventDefault();
    const v = document.querySelector('video');
    if (!v) return;
    document.pictureInPictureElement ? document.exitPictureInPicture() : v.requestPictureInPicture();
  }, true);

  // What plays next, for a taskbar that shows it (Dock Labs' player): the open playlist's next
  // videos, or YouTube's own "Up next" list, five at most. Read by place and by link, not by label, so
  // it works in every language; sent only when it changes. `current` is the title Windows' media
  // controls show (the page's media session), so the taskbar knows the list is for what it shows.
  // `video` is its id, read from the session's own picture, for the app to fetch the large cover.
  const text = (el, sel) => (el.querySelector(sel)?.textContent || '').trim().replace(/\s+/g, ' ');
  const video = el => {
    const a = el.querySelector('a[href*="/watch?v="]');
    const title = text(el, '#video-title, h3') || a?.title || '';
    if (!a || !title) return null;
    return {
      title,
      channel: text(el, '#byline, #channel-name #text, .yt-content-metadata-view-model__metadata-text, .yt-content-metadata-view-model-wiz__metadata-text'),
      time: text(el, 'ytd-thumbnail-overlay-time-status-renderer #text, .yt-badge-shape__text, .badge-shape-wiz__text'),
      url: new URL(a.getAttribute('href'), location.origin).href,
    };
  };
  const upNext = () => {
    if (location.pathname !== '/watch') return [];
    const panel = [...document.querySelectorAll('ytd-playlist-panel-renderer')].find(p => p.offsetParent);
    let list = [];
    if (panel) {
      const items = [...panel.querySelectorAll('ytd-playlist-panel-video-renderer')];
      const at = items.findIndex(i => i.hasAttribute('selected'));
      list = items.slice(at + 1);
    }
    if (!list.length) list = [...document.querySelectorAll('#related yt-lockup-view-model, #related ytd-compact-video-renderer')];
    return list.map(video).filter(Boolean).slice(0, 5);
  };
  let sentNext = '';
  setInterval(() => {
    const session = navigator.mediaSession?.metadata;
    const now = {
      current: session?.title || '',
      video: session?.artwork?.[0]?.src.match(/\/vi(?:_webp)?\/([\w-]{11})\//)?.[1] || '',
      items: upNext(),
    };
    const json = JSON.stringify(now);
    if (json === sentNext) return;
    sentNext = json;
    post({ type: 'upNext', ...now });
  }, 2000);

  // Watch later for the video playing, asked by Dock Labs' player: YouTube's own Save, whose list
  // always starts with Watch later. Ticked only when it says it is not ticked yet, so a second press never
  // takes it out again; then the list is closed.
  // ponytail: follows YouTube's Save list as it is built today; if it changes, nothing is ticked (never untick).
  const watchLater = async () => {
    const meta = document.querySelector('ytd-watch-metadata');
    const button = meta && [...meta.querySelectorAll('#actions button')].find(b => b.querySelector('path[d^="M19 2H5a2 2 0 00-2 2v16.8"]'));
    if (location.pathname !== '/watch' || !button) return 'no video';
    button.click();
    let first = null;
    for (let tries = 0; tries < 30 && !first; tries++) {
      await new Promise(r => setTimeout(r, 100));
      first = document.querySelector('ytd-popup-container ytd-playlist-add-to-option-renderer #checkbox, ytd-popup-container yt-list-item-view-model, ytd-popup-container toggleable-list-item-view-model');
    }
    if (!first) return 'no list';
    const state = (first.matches('[aria-checked],[aria-pressed]') ? first : first.querySelector('[aria-checked],[aria-pressed]'));
    const ticked = state && (state.getAttribute('aria-checked') ?? state.getAttribute('aria-pressed'));
    if (ticked === 'false') (state.matches('button,[role=checkbox],#checkbox') ? state : first).click();
    await new Promise(r => setTimeout(r, 300));
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }));
    return ticked === 'false' ? 'saved' : ticked === 'true' ? 'already' : 'unknown';
  };

  window.__glaze = {
    watchLater,
    update(version, failed) {
      waiting = version;
      trouble = failed;
      update.textContent = trouble ? `Not installed · Try ${version} again` : `Install version ${version}`;
      update.setAttribute('aria-label', trouble ? `${trouble} Try Glaze ${version} again` : `Install version ${version} and restart`);
      window.__glazeTip(update, trouble || 'Install and restart');
      addUpdate();
    },
    css(baseCss, optionsCss) {
      if (baseCss !== null) base.replaceSync(baseCss);
      options.replaceSync(optionsCss);
    },
    background,
    shown(on) {
      onScreen = on;
      if (!on) { clearTimeout(nudge); nudge = null; } else if (!nudge) schedule(10000);
    },
  };
})();
