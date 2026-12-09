window.addEventListener('message', e => {
  if (e.origin && e.origin !== 'null') {
    try {
      const u = new URL(e.origin);
      if (u.hostname !== '127.0.0.1' && u.hostname !== 'localhost' && u.hostname !== 'app.meloberry.local') return;
    } catch { return; }
  }
  const msg = e.data;
  if (!msg || msg.type !== 'mby-theme-override' || typeof msg.theme !== 'string') return;
  const t = msg.theme.toLowerCase();
  if (t !== 'berry' && t !== 'light' && t !== 'dark' && t !== 'paper') return;
  document.documentElement.dataset.theme = t;
  try { e.source?.postMessage({ type: 'mby-theme-applied', theme: t }, e.origin && e.origin !== 'null' ? e.origin : '*'); } catch {}
});
