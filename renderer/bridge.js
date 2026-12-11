// Pont entre l'interface et l'hôte Windows (WebView2) : window.api
(function () {
  const wv = window.chrome && window.chrome.webview;
  const pending = new Map();
  let seq = 0;
  if (wv) {
    wv.addEventListener('message', (e) => {
      const m = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
      if (m.event) { window.dispatchEvent(new CustomEvent('pp:' + m.event, { detail: m.data })); return; }
      const p = pending.get(m.id);
      if (!p) return;
      pending.delete(m.id);
      if (m.ok) p.resolve(m.result); else p.reject(new Error(m.error || 'Erreur'));
    });
  }
  // fichiers : objets File (glisser-déposer) dont l'hôte lit les vrais chemins
  const call = (cmd, args, fichiers) => new Promise((resolve, reject) => {
    if (!wv) return reject(new Error('Application à ouvrir avec « Passe-Plat.exe »'));
    const id = ++seq;
    pending.set(id, { resolve, reject });
    const msg = { id, cmd, args: args === undefined ? null : args };
    if (fichiers && fichiers.length) wv.postMessageWithAdditionalObjects(msg, fichiers);
    else wv.postMessage(msg);
  });
  window.api = { call };
})();
