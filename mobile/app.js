// Passe-Plat — application du téléphone (servie par un PC de la maison, installable sur l'écran d'accueil).
//  - Recevoir : fichiers envoyés à ce téléphone (gardés par un PC jusqu'à leur récupération).
//  - Envoyer : vers n'importe quel PC ou téléphone Passe-Plat du même Wi-Fi. Les fichiers partent en flux
//    (aucune limite de taille ; rien n'est chargé en mémoire).
//  - Scanner : pages photographiées → PDF créé sur le PC choisi.
'use strict';

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const IOS = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
const ANDROID = /Android/.test(navigator.userAgent);
// Appli posée sur l'écran d'accueil d'un iPhone/iPad : elle ne sait pas télécharger (page blanche) ;
// on ouvre Safari (« x-safari-https:// », iOS 17 et plus, https seulement) sur une page relais de GitHub Pages
// qui renvoie vers le fichier sur le PC (adresse après le « # », jamais envoyée à GitHub)
const RELAIS_DL = 'x-safari-https://aucunlien34.github.io/passe-plat/dl.html?v=2#';
const IOS_APPLI = IOS && !!(navigator.standalone || matchMedia('(display-mode: standalone)').matches);

const S = { etat: null, pile: [], pages: [], doc: true, file: [], envoiEnCours: null, retires: new Set() };

function taille(n) {
  n = Number(n) || 0;
  if (n < 1024) return n + ' o';
  if (n < 1048576) return Math.round(n / 1024) + ' Ko';
  if (n < 1073741824) return (n / 1048576).toLocaleString('fr-FR', { maximumFractionDigits: n < 10485760 ? 1 : 0 }) + ' Mo';
  return (n / 1073741824).toLocaleString('fr-FR', { maximumFractionDigits: 1 }) + ' Go';
}

// ---------------- Identité de ce téléphone ----------------
// Gardée dans le stockage local ET dans l'adresse (?d=…&n=…) : sur iPhone, l'appli ajoutée à
// l'écran d'accueil a son propre stockage, séparé de Safari ; l'adresse enregistrée contient l'identité.
const K = { u: 'pp-ident', d: 'pp-appareil', n: 'pp-nom', k: 'pp-cle', nl: 'pp-nom-le' };
function lire(k) {
  const q = new URLSearchParams(location.search).get(k);
  let v = '';
  try { v = localStorage.getItem(K[k]) || ''; } catch {}
  return v || q || '';
}
function moi() { return { u: lire('u'), d: lire('d'), n: lire('n'), k: lire('k') }; }
// Code famille : celui du QR code (adresse « ?k=… ») l'emporte sur l'ancien
const normCode = (s) => String(s || '').trim().toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\s+/g, '');
(function () {
  const q = new URLSearchParams(location.search).get('k');
  if (q) { try { localStorage.setItem(K.k, normCode(q)); } catch {} }
})();
function enregistrerCode(k) { try { localStorage.setItem(K.k, normCode(k)); } catch {} const m = moi(); if (m.d && m.n) enregistrerMoi(m.d, m.n, normCode(k)); }
// (l'identifiant « u » des versions avant 0.2.0 n'est plus utilisé : tous les appareils se voient)
function enregistrerMoi(d, n, k) {
  if (k === undefined) k = lire('k');
  try { localStorage.setItem(K.d, d); localStorage.setItem(K.n, n); } catch {}
  history.replaceState(null, '', location.pathname + '?d=' + encodeURIComponent(d) + '&n=' + encodeURIComponent(n) + (k ? '&k=' + encodeURIComponent(k) : ''));
}
// Date du dernier changement de nom (ici ou depuis un PC) : un renommage plus ancien n'est pas repris
function nomLe() { try { return Date.parse(localStorage.getItem(K.nl) || '') || 0; } catch { return 0; } }
function noterNomLe(iso) { try { localStorage.setItem(K.nl, iso || new Date().toISOString()); } catch {} }
// Renommé depuis un PC de la maison : on adopte le nouveau nom
function adopterNom(r) {
  const m = moi();
  if (!r || !r.nom || !m.d || r.nom === m.n) return;
  if ((Date.parse(r.le) || 0) <= nomLe()) return;
  enregistrerMoi(m.d, r.nom);
  noterNomLe(r.le);
  if (haut() === accueil) $('#sousTitre').textContent = r.nom;
  toast('Ce téléphone s’appelle maintenant « ' + r.nom + ' »', 4000);
}
function nouvelId() {
  const a = new Uint8Array(8);
  (crypto && crypto.getRandomValues ? crypto.getRandomValues(a) : a.forEach((_, i) => { a[i] = Math.random() * 256; }));
  return [...a].map((x) => x.toString(16).padStart(2, '0')).join('');
}
const entetes = () => { const m = moi(); return { 'X-PP-User': encodeURIComponent(m.u), 'X-PP-Device': m.d, 'X-PP-Nom': encodeURIComponent(m.n), 'X-PP-Cle': encodeURIComponent(m.k) }; };
const qMoi = () => { const m = moi(); return 'u=' + encodeURIComponent(m.u) + '&d=' + encodeURIComponent(m.d) + '&n=' + encodeURIComponent(m.n) + (m.k ? '&k=' + encodeURIComponent(m.k) : ''); };

// ---------------- Réseau ----------------
async function api(chemin, opts = {}) {
  let r;
  try { r = await fetch(chemin, { ...opts, headers: { 'Content-Type': 'application/json', ...entetes(), ...(opts.headers || {}) } }); }
  catch { throw Object.assign(new Error('Passe-Plat injoignable'), { reseau: true }); }
  let d = {};
  try { d = await r.json(); } catch {}
  if (!r.ok || d.err) throw Object.assign(new Error(d.err || 'Erreur ' + r.status), { cle: !!d.cle });
  return d;
}

// Envoi en flux (le fichier n'est pas lu en mémoire : le navigateur le lit au fil de l'eau)
function posterFichier(url, corps, type, progres) {
  return new Promise((resolve, reject) => {
    const x = new XMLHttpRequest();
    x.open('POST', url);
    const h = entetes();
    Object.keys(h).forEach((k) => x.setRequestHeader(k, h[k]));
    x.setRequestHeader('Content-Type', type || 'application/octet-stream');
    x.upload.onprogress = (e) => { if (e.lengthComputable) progres(e.loaded, e.total); };
    x.onload = () => {
      let d = {};
      try { d = JSON.parse(x.responseText); } catch {}
      if (x.status !== 200 || d.err) return reject(Object.assign(new Error(d.err || 'Erreur ' + x.status), { cle: !!d.cle }));
      resolve(d);
    };
    x.onerror = () => reject(Object.assign(new Error('Connexion interrompue'), { reseau: true }));
    x.onabort = () => reject(Object.assign(new Error('Envoi annulé'), { annule: true }));
    S.xhr = x;
    x.send(corps);
  });
}

// ---------------- Navigation ----------------
function toast(msg, ms = 2800) {
  const t = $('#toast');
  t.textContent = msg; t.hidden = false;
  clearTimeout(toast.t); toast.t = setTimeout(() => { t.hidden = true; }, ms);
}
function entete(titre, sous = '', retour = false, reglages = false) {
  $('#titre').textContent = titre;
  $('#sousTitre').textContent = sous;
  $('#retour').hidden = !retour;
  $('#reglages').hidden = !reglages;
}
function aller(ecran, ...args) { S.pile.push([ecran, args]); ecran(...args); window.scrollTo(0, 0); Eveil.maj(); }
function retour() {
  if (S.pile.length > 1) S.pile.pop();
  const [ecran, args] = S.pile[S.pile.length - 1] || [accueil, []];
  ecran(...args);
  Eveil.maj();
}
const haut = () => (S.pile[S.pile.length - 1] || [null])[0];
// Écran allumé : pendant un envoi, et sur l'écran du scan (jusqu'à l'envoi du PDF)
function besoinEveil() { return !!S.envoiEnCours || !!S.scanEnvoi || (haut() === ecranScan && !S.scanEnvoye); }
// ---------------- Écran allumé pendant les envois et le scan ----------------
// L'API « Wake Lock » n'existe qu'en https ; ici (http du PC) on joue en boucle une mini-vidéo silencieuse,
// invisible, ce qui empêche la mise en veille. Technique et vidéos de NoSleep.js (licence MIT, © Rich Tibbett).
const VID_WEBM = 'data:video/webm;base64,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';
const VID_MP4 = 'data:video/mp4;base64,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';
const Eveil = (() => {
  let video = null, verrou = null, actif = false;
  const natif = () => 'wakeLock' in navigator && window.isSecureContext;
  function lancer() {
    if (natif()) {
      if (!verrou) navigator.wakeLock.request('screen').then((v) => { verrou = v; v.addEventListener('release', () => { verrou = null; }); }).catch(() => {});
      return;
    }
    if (!video) {
      video = document.createElement('video');
      video.setAttribute('title', 'Écran allumé'); video.setAttribute('playsinline', '');
      for (const [t, d] of [['webm', VID_WEBM], ['mp4', VID_MP4]]) { const s = document.createElement('source'); s.src = d; s.type = 'video/' + t; video.appendChild(s); }
      video.addEventListener('loadedmetadata', () => {
        if (video.duration <= 1) video.setAttribute('loop', '');
        else video.addEventListener('timeupdate', () => { if (video.currentTime > 0.5) video.currentTime = Math.random(); });
      });
    }
    if (video.paused) video.play().catch(() => {});
  }
  function arreter() { if (verrou) { verrou.release().catch(() => {}); verrou = null; } if (video && !video.paused) video.pause(); }
  // À appeler à chaque changement d'écran ou d'envoi (de préférence pendant un toucher : iOS l'exige pour la vidéo)
  function maj() { actif = besoinEveil(); if (actif) lancer(); else arreter(); }
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible' && actif) lancer(); });
  document.addEventListener('pointerdown', () => { if (actif) lancer(); }, true);
  return { maj, etat: () => ({ actif, verrou: !!verrou, video: !!video && !video.paused }) };
})();
$('#retour').onclick = () => {
  if (S.pages.length && haut() === ecranScan && !confirm('Abandonner les pages photographiées ?')) return;
  if (haut() === ecranScan) { viderPages(); sauverScan(); }
  retour();
};
$('#reglages').onclick = () => aller(ecranReglages);

// ---------------- Démarrage ----------------
async function demarrer() {
  clearTimeout(S.relance);
  const m = moi();
  if (!m.d || !m.n) return ecranInscription();
  enregistrerMoi(m.d, m.n);
  if (await charger()) {
    S.pile = []; aller(accueil);
    if (await restaurerScan()) { aller(ecranScan); toast('Pages du scan récupérées', 2500); }
  }
}

async function charger() {
  if (!S.etat) $('#ecran').innerHTML = '<div class="centre muted">Connexion…</div>';
  try {
    const e = await api('/api/etat');
    if (S.version && e.version && e.version !== S.version && !S.envoiEnCours && !S.pages.length) { location.reload(); return false; }
    S.version = e.version || S.version;
    S.etat = e;
    adopterNom(e.renomme);
    return true;
  } catch (e) {
    if (e.cle) { S.etat = null; ecranCode(e.message); return false; }
    if (!S.etat) ecranInjoignable(e);
    return false;
  }
}

// Actualisation régulière tant que l'appli est affichée
setInterval(async () => {
  if (document.visibilityState !== 'visible' || !S.etat) return;
  if (await charger()) majAccueil();
}, 3000);
S.vuLe = 0;
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState !== 'visible') return;
  S.vuLe = Date.now();
  if (!S.envoiEnCours && S.file.some((x) => x.etat === 'attente')) suivant();
});
document.addEventListener('visibilitychange', async () => {
  if (document.visibilityState === 'visible' && S.etat && await charger()) majAccueil();
});

function ecranInjoignable(e) {
  entete('Passe-Plat');
  $('#ecran').innerHTML = `<div class="centre"><div class="gros">📡</div>
      <p><b>${e.reseau ? 'Recherche de Passe-Plat sur le réseau…' : esc(e.message)}</b></p>
      <p class="muted small" id="relance"></p></div>
    ${e.reseau ? `<div class="notice warn"><ul class="etapes" style="margin:0">
      <li>Le téléphone doit être connecté au <b>Wi-Fi de la maison</b> (pas en 4G/5G).</li>
      <li><b>Passe-Plat</b> doit être ouvert sur un des PC de la maison.</li></ul></div>` : ''}
    <button class="btn primary large" id="reessayer">Réessayer maintenant</button>`;
  $('#reessayer').onclick = demarrer;
  let n = 5;
  const tic = () => {
    if (!$('#relance')) return;
    if (n <= 0) return demarrer();
    $('#relance').textContent = `Nouvel essai dans ${n} s`;
    n--; S.relance = setTimeout(tic, 1000);
  };
  tic();
}

// ---------------- Code famille ----------------
// Demandé quand le PC en a un (Paramètres › Sécurité sur le PC). Il est aussi dans le QR code.
function ecranCode(msg) {
  if (haut() === ecranCode && $('#code')) return;
  S.pile = [[ecranCode, [msg]]];
  const deja = !!moi().k;
  entete('Code famille');
  $('#ecran').innerHTML = `<div class="centre"><div class="gros">🔒</div>
      <p><b>${deja ? 'Code famille incorrect' : 'Code famille demandé'}</b></p></div>
    <p>Les PC Passe-Plat de la maison sont protégés par un code. Tapez-le une fois : ce téléphone le retiendra.</p>
    <p class="small muted">Il est affiché sur le PC : Passe-Plat › Paramètres › Sécurité. (Scanner le QR code de « Ajouter un téléphone » le donne aussi.)</p>
    <input class="champ" id="code" autocomplete="off" autocapitalize="none" autocorrect="off" spellcheck="false" placeholder="Code famille" maxlength="40">
    <button class="btn primary large" id="valider">Valider</button>`;
  const valider = () => {
    const k = normCode($('#code').value);
    if (!k) return toast('Tapez le code famille.');
    enregistrerCode(k);
    S.pile = [];
    demarrer();
  };
  $('#valider').onclick = valider;
  $('#code').onkeydown = (e) => { if (e.key === 'Enter') valider(); };
}

// ---------------- Inscription / réglages ----------------
function nomParDefaut() { return IOS ? (/iPad/.test(navigator.userAgent) ? 'iPad' : 'iPhone') : ANDROID ? 'Téléphone Android' : 'Téléphone'; }

function formulaireIdentite(bouton) {
  const m = moi();
  return `
    <label class="lib">Nom de ce téléphone</label>
    <input class="champ" id="nomTel" value="${esc(m.n)}" maxlength="40" autocomplete="off" placeholder="ex. ${esc(nomParDefaut())} de Marion">
    <p class="small muted" style="margin-top:0">C’est le nom que verront les autres appareils de la maison.</p>
    <button class="btn primary large" id="valider">${bouton}</button>`;
}

function lireFormulaire() {
  const n = $('#nomTel').value.trim();
  if (!n) { toast('Donnez un nom à ce téléphone.'); return null; }
  return { n };
}

function ecranInscription() {
  entete('Bienvenue');
  $('#ecran').innerHTML = `<div class="centre"><img src="icon-192.png" class="logo" alt=""></div>
    <p>Passe-Plat échange des fichiers entre tous les PC et téléphones de la maison (même Wi-Fi), et sert de scanner pour les PC.</p>
    ${formulaireIdentite('Continuer')}`;
  $('#valider').onclick = () => {
    const f = lireFormulaire();
    if (!f) return;
    enregistrerMoi(moi().d || nouvelId(), f.n);
    noterNomLe();
    ecranInstaller();
  };
}

function ecranInstaller() {
  const installee = navigator.standalone || matchMedia('(display-mode: standalone)').matches;
  if (installee) return demarrer();
  entete('Installer Passe-Plat');
  $('#ecran').innerHTML = `<div class="centre"><div class="gros">📲</div><p><b>Ajoutez Passe-Plat à l’écran d’accueil</b></p></div>
    <div class="notice">
      ${IOS ? '<ol class="etapes" style="margin:0"><li>Touchez <b>Partager</b> (carré avec une flèche, en bas de Safari).</li><li>Choisissez <b>« Sur l’écran d’accueil »</b>, puis <b>Ajouter</b>.</li><li>Ouvrez ensuite <b>Passe-Plat</b> depuis l’icône.</li></ol>'
        : '<ol class="etapes" style="margin:0"><li>Menu <b>⋮</b> de Chrome (en haut à droite).</li><li><b>« Ajouter à l’écran d’accueil »</b> puis <b>« Ajouter »</b> (Chrome crée un raccourci : c’est normal, il ne propose pas « Installer » pour une appli de la maison).</li></ol>'}</div>
    <button class="btn primary large" id="continuer">Plus tard, continuer ici</button>`;
  $('#continuer').onclick = demarrer;
}

function ecranReglages() {
  entete('Réglages', '', true);
  const e = S.etat || {};
  $('#ecran').innerHTML = formulaireIdentite('Enregistrer') + `
    <label class="lib" style="margin-top:18px">Code famille</label>
    <input class="champ" id="codeRg" value="${esc(moi().k)}" autocomplete="off" autocapitalize="none" autocorrect="off" spellcheck="false" placeholder="aucun" maxlength="40">
    <p class="small muted" style="margin-top:0">Celui des PC de la maison (Paramètres › Sécurité sur le PC).</p>
    <p class="small muted" style="margin-top:22px">Connecté via le PC « ${esc(e.passerelle || '?')} » · version ${esc(e.version || '?')}</p>
    ${navigator.standalone || matchMedia('(display-mode: standalone)').matches ? '' : '<button class="btn large" id="installer">Ajouter à l’écran d’accueil</button>'}`;
  $('#valider').onclick = async () => {
    const f = lireFormulaire();
    if (!f) return;
    if (f.n !== moi().n) noterNomLe();
    enregistrerMoi(moi().d, f.n, normCode($('#codeRg').value));
    try { localStorage.setItem(K.k, normCode($('#codeRg').value)); } catch {}
    S.etat = null;
    toast('Enregistré.');
    await demarrer();
  };
  const i = $('#installer'); if (i) i.onclick = ecranInstaller;
}

// ---------------- Accueil ----------------
function accueil() {
  const m = moi();
  entete('Passe-Plat', m.n, false, true);
  $('#ecran').innerHTML = '<div id="zScans"></div><div id="zRecus"></div><div id="zEnvoyer"></div><div id="zAttente"></div>';
  majAccueil();
}

function majAccueil() {
  if (haut() !== accueil || !S.etat) return;
  const e = S.etat;
  const m = moi();
  // Demandes de scan venant d'un PC
  $('#zScans').innerHTML = (e.scans || []).map((s) => `<button class="tuile scan" data-scan="${esc(s.pc)}"><span class="ico">📷</span>
    <span><b>« ${esc(s.pcNom)} » attend un scan</b><span class="muted small">Touchez pour photographier le document</span></span></button>`).join('');
  $$('[data-scan]').forEach((b) => b.onclick = () => { viderPages(); S.nomScan = ''; S.pcScan = b.dataset.scan; aller(ecranScan); });

  // À recevoir
  const recus = (e.recus || []).filter((x) => !S.retires.has(x.id));
  $('#zRecus').innerHTML = recus.length ? `<h2>À recevoir</h2>` + recus.map(carteRecu).join('') : '';
  $$('[data-voir]').forEach((b) => b.onclick = () => visionner(recus.find((x) => x.id === b.dataset.voir)));
  $$('[data-lien]').forEach((b) => b.onclick = () => copierLien(b.dataset.lien));
  $$('[data-retirer]').forEach((b) => b.onclick = async () => {
    const x = recus.find((y) => y.id === b.dataset.retirer);
    S.retires.add(x.id);
    majAccueil();
    try { await api('/api/retirer?pc=' + encodeURIComponent(x.pc) + '&id=' + encodeURIComponent(x.id), { method: 'POST' }); } catch (er) { toast(er.message); }
  });

  // Envoyer
  const autres = (e.appareils || []).filter((a) => !a.moi);
  $('#zEnvoyer').innerHTML = `<h2>Envoyer vers</h2>
    ${autres.length ? `<div class="appareils">${autres.map((a) => `<button class="appareil ${a.enLigne ? 'on' : ''}" data-dest="${esc(a.id)}">
      <span class="ico">${a.type === 'pc' ? '💻' : '📱'}</span><b>${esc(a.nom)}</b>
      <span class="small muted"><i></i>${a.type === 'pc' ? (a.enLigne ? 'allumé' : 'éteint') : (a.enLigne ? 'appli ouverte' : 'à l’ouverture')}</span></button>`).join('')}</div>`
      : `<div class="vide">Aucun autre appareil Passe-Plat sur ce Wi-Fi pour l’instant.<br><span class="small">Installez Passe-Plat sur les autres PC et téléphones de la maison.</span></div>`}
    <button class="tuile" id="tScan"><span class="ico">📄</span><span><b>Scanner un document vers un PC</b>
      <span class="muted small">Photographiez les pages : le PDF est créé sur le PC</span></span></button>`;
  $$('[data-dest]').forEach((b) => b.onclick = () => choisirAEnvoyer(autres.find((a) => a.id === b.dataset.dest)));
  $('#tScan').onclick = () => { viderPages(); S.nomScan = ''; S.pcScan = ''; aller(ecranScan); };

  // Envoyés, pas encore récupérés
  const att = e.envoyes || [];
  $('#zAttente').innerHTML = att.length ? `<h2>Envoyés, en attente</h2>` + att.map((x) => `<div class="item">
    <span class="corps"><span class="l1">${esc(x.nom)}</span><span class="l2">→ ${esc(x.destNom)} · ${taille(x.taille)} · ${x.statut === 'erreur' ? 'échec : ' + esc(x.erreur) : x.destType === 'pc' ? 'sera envoyé dès que le PC sera allumé' : 'attend l’ouverture de Passe-Plat'}</span></span>
    <button class="mini" data-annuler="${esc(x.id)}" data-pc="${esc(x.pc)}" aria-label="Annuler">✕</button></div>`).join('') : '';
  $$('[data-annuler]').forEach((b) => b.onclick = async () => {
    if (!confirm('Annuler cet envoi ?')) return;
    try { await api('/api/retirer?pc=' + encodeURIComponent(b.dataset.pc) + '&id=' + encodeURIComponent(b.dataset.annuler), { method: 'POST' }); await charger(); majAccueil(); } catch (er) { toast(er.message); }
  });
}

const EXT_IMG = /\.(jpe?g|png|gif|webp|heic|heif)$/i, EXT_VID = /\.(mp4|mov|m4v|webm)$/i;
const urlFichier = (x, dl) => '/api/fichier?pc=' + encodeURIComponent(x.pc) + '&id=' + encodeURIComponent(x.id) + '&' + qMoi() + (dl ? '&dl=1' : '');

function carteRecu(x) {
  const img = EXT_IMG.test(x.nom), vid = EXT_VID.test(x.nom);
  const pret = x.statut === 'livre';
  // iPhone : Safari s'ouvre et propose « Télécharger » (fichier rangé dans Fichiers › Téléchargements)
  const lien = location.origin + urlFichier(x, true);
  const dl = IOS_APPLI
    ? `<a class="btn ${img || vid ? '' : 'primary'}" href="${esc(RELAIS_DL + encodeURIComponent(lien))}">⬇ Télécharger avec Safari</a><button class="mini" data-lien="${esc(lien)}" aria-label="Copier le lien">🔗</button>`
    : `<a class="btn ${img || vid ? '' : 'primary'}" href="${esc(urlFichier(x, true))}" ${ANDROID ? 'download="' + esc(x.nom) + '"' : 'target="_blank" rel="noopener"'}>⬇ Télécharger</a>`;
  return `<div class="recu ${pret ? 'fait' : ''}">
    <div class="l1">${img ? '🖼' : vid ? '🎬' : '📄'} ${esc(x.nom)}</div>
    <div class="l2">de ${esc(x.deNom)} · ${taille(x.taille)}${pret ? ' · <b>récupéré</b>' : ''}</div>
    <div class="actions">
      ${img ? `<button class="btn primary" data-voir="${esc(x.id)}">Voir / enregistrer</button>` : ''}
      ${vid ? `<a class="btn primary" href="${esc(urlFichier(x, false))}" target="_blank" rel="noopener">▶ Ouvrir</a>` : ''}
      ${dl}
      <button class="mini" data-retirer="${esc(x.id)}" aria-label="Retirer">✕</button>
    </div>
    ${IOS_APPLI ? `<p class="small muted">Le téléchargement s’ouvre dans Safari : touchez « Télécharger », le fichier arrive dans l’app Fichiers › Téléchargements${vid ? ' (puis Partager › « Enregistrer la vidéo » pour la mettre dans Photos)' : img ? ' (puis Partager › « Enregistrer l’image »)' : ''}. Si Safari ne s’ouvre pas : touchez 🔗 et collez le lien dans Safari.</p>`
      : vid && IOS ? '<p class="small muted">Vidéo : ouvrez-la puis touchez Partager › « Enregistrer la vidéo ».</p>' : ''}
  </div>`;
}

// Photo affichée dans l'appli : appui long › « Enregistrer dans Photos » (iPhone) / « Télécharger l'image » (Android)
function visionner(x) {
  if (!x) return;
  const v = $('#visionneuse');
  v.innerHTML = `<div class="haut"><button id="fermerVis">✕ Fermer</button><span>${esc(x.nom)}</span></div>
    <div class="image"><img src="${esc(urlFichier(x, false))}" alt=""></div>
    <p class="astuce">${IOS ? 'Appui long sur la photo › <b>Enregistrer dans Photos</b>' : 'Appui long sur la photo › <b>Télécharger l’image</b>'}</p>`;
  v.hidden = false;
  v.className = 'visionneuse';
  $('#fermerVis').onclick = () => { v.hidden = true; v.innerHTML = ''; };
}

// Copie d'un lien (en http, l'API presse-papiers moderne n'est pas disponible : ancienne méthode)
function copierLien(t) {
  const z = document.createElement('textarea');
  z.value = t; z.setAttribute('readonly', ''); z.style.cssText = 'position:fixed;top:0;left:0;opacity:0;font-size:16px';
  document.body.appendChild(z); z.focus(); z.setSelectionRange(0, t.length);
  let ok = false; try { ok = document.execCommand('copy'); } catch {}
  document.body.removeChild(z);
  if (ok) toast('Lien copié : collez-le dans la barre d’adresse de Safari', 3500);
  else prompt('Copiez ce lien puis collez-le dans Safari :', t);
}

// ---------------- Envoi de fichiers ----------------
// Toucher un appareil : choisir la source (galerie de photos/vidéos ou tous les fichiers)
function choisirAEnvoyer(dest) {
  if (!dest) return;
  const v = $('#visionneuse');
  v.className = 'visionneuse fiche';
  v.innerHTML = `<div class="carte-fiche">
    <b>Envoyer à « ${esc(dest.nom)} »</b>
    <div class="sources">
      <button class="tuile" id="srcGalerie"><span class="ico">🖼</span><span><b>Galerie</b><span class="muted small">Photos et vidéos du téléphone</span></span></button>
      <button class="tuile" id="srcFichiers"><span class="ico">📁</span><span><b>Fichiers</b><span class="muted small">Documents, téléchargements, tout type de fichier</span></span></button>
    </div>
    <div class="actions"><button class="btn" id="srcNon">Annuler</button></div></div>`;
  v.hidden = false;
  const fermer = () => { v.hidden = true; v.innerHTML = ''; v.className = 'visionneuse'; v.onclick = null; };
  $('#srcNon').onclick = fermer;
  v.onclick = (e) => { if (e.target === v) fermer(); };
  // Le sélecteur s'ouvre pendant le toucher (obligatoire sur iPhone)
  $('#srcGalerie').onclick = () => { fermer(); ouvrirSelecteur(dest, true); };
  $('#srcFichiers').onclick = () => { fermer(); ouvrirSelecteur(dest, false); };
}
function ouvrirSelecteur(dest, galerie) {
  document.querySelectorAll('input.pp-fichier').forEach((x) => x.remove());
  const inp = document.createElement('input');
  inp.type = 'file'; inp.multiple = true; inp.className = 'pp-fichier';
  if (galerie) inp.accept = 'image/*,video/*'; // Android : ouvre la galerie (sélecteur de photos) ; iPhone : la Photothèque
  inp.style.cssText = 'position:fixed;left:-1000px;top:0;width:1px;height:1px;opacity:0';
  inp.onchange = () => { const f = [...(inp.files || [])]; inp.remove(); if (f.length) confirmerEnvoi(dest, f); };
  document.body.appendChild(inp);
  inp.click();
}

// Noms lisibles : le sélecteur d'Android donne souvent des noms illisibles (« 1000012345.jpg », « 07768dca5c…jpg »)
const EXT_TYPE = { "image/jpeg": ".jpg", "image/png": ".png", "image/heic": ".heic", "image/webp": ".webp", "image/gif": ".gif", "video/mp4": ".mp4", "video/quicktime": ".mov", "application/pdf": ".pdf" };
function nomLisible(f) {
  const nom = f.name || "";
  const i = nom.lastIndexOf(".");
  let base = i > 0 ? nom.slice(0, i) : nom, ext = i > 0 ? nom.slice(i) : (EXT_TYPE[f.type] || "");
  const illisible = !base || /^\d{6,}$/.test(base) || (/^[0-9a-f_-]{16,}$/i.test(base) && /\d/.test(base) && /[a-f]/i.test(base)) || /^(image|video|document|file|fichier|photo|img)[_-]?\d*$/i.test(base);
  if (!illisible) return nom;
  const d = new Date(f.lastModified || Date.now()), z = (n) => String(n).padStart(2, "0");
  const quand = d.getFullYear() + "-" + z(d.getMonth() + 1) + "-" + z(d.getDate()) + " " + z(d.getHours()) + "h" + z(d.getMinutes());
  const genre = /^image\//.test(f.type) ? "Photo" : /^video\//.test(f.type) ? "Vidéo" : "Fichier";
  return genre + " du " + quand + ext;
}

// Fiche avant l'envoi : noms modifiables (les doublons reçoivent (2), (3)… sur le PC)
function confirmerEnvoi(dest, fichiers) {
  const v = $("#visionneuse");
  const noms = fichiers.map(nomLisible);
  v.className = "visionneuse fiche";
  v.innerHTML = `<div class="carte-fiche">
    <b>Envoyer ${fichiers.length > 1 ? fichiers.length + " fichiers" : "1 fichier"} à « ${esc(dest.nom)} »</b>
    <p class="small muted" style="margin:4px 0 10px">Vous pouvez renommer avant l’envoi.</p>
    <div class="noms">${fichiers.map((f, i) => `<label><span class="small muted">${taille(f.size)}</span><input class="champ" data-n="${i}" value="${esc(noms[i])}" maxlength="120" autocomplete="off"></label>`).join("")}</div>
    <div class="actions"><button class="btn" id="ficheNon">Annuler</button><button class="btn primary" id="ficheOui">Envoyer</button></div></div>`;
  v.hidden = false;
  const fermer = () => { v.hidden = true; v.innerHTML = ""; v.className = "visionneuse"; };
  $("#ficheNon").onclick = fermer;
  $("#ficheOui").onclick = () => {
    const choisis = fichiers.map((f, i) => {
      let n = ($(`[data-n="${i}"]`).value || "").trim().replace(/[\\/]/g, "-") || noms[i];
      const ext = (noms[i].match(/\.[^.]+$/) || [""])[0];
      if (ext && !/\.[^.]+$/.test(n)) n += ext;     // extension conservée si effacée par erreur
      return { f, nom: n };
    });
    fermer();
    ajouterEnvois(dest, choisis);
  };
}

function ajouterEnvois(dest, fichiers) {
  for (const x of fichiers) S.file.push({ dest, f: x.f, nom: x.nom, fait: 0, etat: 'attente' });
  dessinerEnvois();
  if (!S.envoiEnCours) suivant();
}

async function suivant() {
  const t = S.file.find((x) => x.etat === 'attente');
  if (!t) { S.envoiEnCours = null; dessinerEnvois(); Eveil.maj(); return; }
  if (document.visibilityState !== 'visible') { S.envoiEnCours = null; Eveil.maj(); return; } // reprise au retour sur l'appli
  S.envoiEnCours = t;
  Eveil.maj();
  t.etat = 'envoi';
  dessinerEnvois();
  const url = '/api/envoyer?dest=' + encodeURIComponent(t.dest.id) + '&destType=' + t.dest.type + '&destNom=' + encodeURIComponent(t.dest.nom) + '&nom=' + encodeURIComponent(t.nom || t.f.name || 'fichier');
  try {
    const r = await posterFichier(url, t.f, t.f.type, (n) => { t.fait = n; majProgres(t); });
    t.etat = 'ok';
    t.info = r.attente ? (t.dest.type === 'pc' ? 'gardé jusqu’à ce que le PC soit allumé' : 'prêt, à récupérer sur ' + t.dest.nom) : 'reçu sur ' + (r.pc || t.dest.nom);
  } catch (e) {
    t.etat = e.annule ? 'annule' : 'erreur';
    t.info = e.reseau ? 'connexion coupée (Wi-Fi de la maison ? PC allumé ?)' : e.message;
    // Coupé parce que l'appli est passée en arrière-plan (autre appli, écran verrouillé) : on reprendra au retour
    if (e.reseau && !e.annule && (document.visibilityState !== 'visible' || Date.now() - S.vuLe < 3000) && (t.essais = (t.essais || 0) + 1) <= 3) { t.etat = 'attente'; t.fait = 0; t.info = 'reprendra au retour sur Passe-Plat'; }
  }
  S.xhr = null;
  suivant();
  charger().then((ok) => ok && majAccueil());
}

function majProgres(t) {
  const i = S.file.indexOf(t);
  const bar = $(`#envois [data-i="${i}"] .prog div`);
  if (bar) bar.style.width = (100 * t.fait / Math.max(1, t.f.size)).toFixed(1) + '%';
  const l = $(`#envois [data-i="${i}"] .l2`);
  if (l) l.textContent = `${taille(t.fait)} sur ${taille(t.f.size)}`;
}

function dessinerEnvois() {
  const z = $('#envois');
  document.body.classList.toggle('a-envois', S.file.length > 0);
  if (!S.file.length) { z.hidden = true; return; }
  const fini = !S.file.some((x) => x.etat === 'attente' || x.etat === 'envoi');
  const ok = S.file.filter((x) => x.etat === 'ok').length;
  z.hidden = false;
  z.innerHTML = `<div class="tete"><b>${fini ? `Envoi terminé : ${ok} sur ${S.file.length}` : 'Envoi en cours…'}</b>
      ${fini ? '<button class="mini" id="fermerEnvois">✕</button>' : '<button class="mini" id="stopEnvois">Arrêter</button>'}</div>
    ${fini ? '' : '<p class="small muted" style="margin:0 0 6px">L’écran reste allumé : gardez Passe-Plat affiché jusqu’à la fin (s’il passe en arrière-plan, l’envoi reprendra au retour).</p>'}
    <div class="lst">${S.file.map((t, i) => `<div class="env ${t.etat}" data-i="${i}">
      <div class="l1">${t.etat === 'ok' ? '✅' : t.etat === 'erreur' ? '⚠️' : t.etat === 'annule' ? '⏹' : '⬆'} ${esc(t.nom || t.f.name)} <span class="muted">→ ${esc(t.dest.nom)}</span></div>
      ${t.etat === 'envoi' ? `<div class="prog"><div style="width:${(100 * t.fait / Math.max(1, t.f.size)).toFixed(1)}%"></div></div><div class="l2 small muted">${taille(t.fait)} sur ${taille(t.f.size)}</div>`
        : `<div class="l2 small muted">${taille(t.f.size)}${t.info ? ' · ' + esc(t.info) : ''}</div>`}</div>`).join('')}</div>`;
  const f = $('#fermerEnvois'); if (f) f.onclick = () => { S.file = []; dessinerEnvois(); };
  const s = $('#stopEnvois'); if (s) s.onclick = () => {
    if (!confirm('Arrêter les envois ?')) return;
    S.file.forEach((x) => { if (x.etat === 'attente') { x.etat = 'annule'; x.info = 'annulé'; } });
    if (S.xhr) S.xhr.abort();
    dessinerEnvois();
  };
}

window.addEventListener('beforeunload', (e) => { if (S.envoiEnCours) { e.preventDefault(); e.returnValue = ''; } });

// ---------------- Scanner ----------------
const PC_SCAN = 'pp-pc-scan';
function ecranScan() {
  S.scanEnvoye = false;
  const pcs = (S.etat.appareils || []).filter((a) => a.type === 'pc' && a.enLigne);
  if (!S.pcScan) {
    let c = '';
    try { c = localStorage.getItem(PC_SCAN) || ''; } catch {}
    S.pcScan = pcs.some((p) => p.id === c) ? c : (pcs[0] || {}).id || '';
  }
  entete('Scanner', 'Le PDF sera créé sur le PC', true);
  dessinerScan();
}

function dessinerScan() {
  const pcs = (S.etat.appareils || []).filter((a) => a.type === 'pc' && a.enLigne);
  $('#ecran').innerHTML = `
    ${pcs.length ? `<h2 style="margin-top:4px">Vers quel PC ?</h2><div class="choix">${pcs.map((p) => `<button data-pc="${esc(p.id)}" class="${p.id === S.pcScan ? 'on' : ''}">💻 ${esc(p.nom)}</button>`).join('')}</div>`
      : '<div class="notice warn">Aucun de vos PC n’est allumé avec Passe-Plat ouvert.</div>'}
    <p class="small muted" style="margin:12px 2px 0">Nom du fichier (facultatif) :</p>
    <input class="champ" id="nomScan" value="${esc(S.nomScan || '')}" maxlength="80" placeholder="Scan du ${new Date().toLocaleDateString('fr-FR')}" autocomplete="off" style="margin-bottom:4px">
    <div class="actions">
      <button class="btn primary" id="bPhoto">📷 ${S.pages.length ? 'Page suivante' : 'Photographier'}</button>
      <button class="btn" id="bPhotos">🖼 Photos</button>
    </div>
    <label class="check"><input type="checkbox" id="doc" ${S.doc ? 'checked' : ''}><span>Rendu « document » (noir et blanc, contrasté)</span></label>
    ${S.pages.length ? `<div class="pages">${S.pages.map((p, i) => `
      <div class="page"><span class="num">${i + 1}</span>
        <div class="vue"><img src="${vueDoc(p) || p.apercu || p.src}" data-rg="${i}" class="${S.doc && !vueDoc(p) ? 'doc' : ''}" style="${p.apercu || vueDoc(p) ? '' : `transform:rotate(${p.rot}deg)${p.rot % 180 ? ';max-width:160px;max-height:130px' : ''}`}" alt=""></div>
        <div class="outils">
          <button data-g="${i}" aria-label="Vers la gauche" ${i ? '' : 'disabled'}>◀</button>
          <button data-rg="${i}" aria-label="Rogner">✂</button>
          <button data-r="${i}" aria-label="Pivoter">↻</button>
          <button data-x="${i}" aria-label="Supprimer">🗑</button>
        </div></div>`).join('')}</div>`
      : `<div class="vide">Photographiez chaque page du document, dans l’ordre.<br><span class="small">Posez la feuille à plat, bien éclairée, en remplissant l’écran.</span></div>`}
    <div class="pied"><button class="btn primary large" id="bEnvoyer" ${S.pages.length && S.pcScan ? '' : 'disabled'}>Envoyer au PC${S.pages.length ? ` (${S.pages.length} page${S.pages.length > 1 ? 's' : ''})` : ''}</button></div>`;
  $('#bPhoto').onclick = () => choisirPhotos(true);
  $('#bPhotos').onclick = () => choisirPhotos(false);
  $('#doc').onchange = (e) => { S.doc = e.target.checked; dessinerScan(); };
  $$('[data-r]').forEach((b) => b.onclick = async () => { const p = S.pages[+b.dataset.r]; p.rot = (p.rot + 90) % 360; if (p.coins) { p.coins = tournerCoins(p.coins); try { await majApercu(p); } catch {} } dessinerScan(); });
  $$('[data-rg]').forEach((b) => b.onclick = () => rogner(+b.dataset.rg));
  $$('[data-x]').forEach((b) => b.onclick = () => { if (confirm('Supprimer la page ' + (+b.dataset.x + 1) + ' ?')) { libererPage(S.pages.splice(+b.dataset.x, 1)[0]); dessinerScan(); } });
  $$('[data-g]').forEach((b) => b.onclick = () => { const i = +b.dataset.g; [S.pages[i - 1], S.pages[i]] = [S.pages[i], S.pages[i - 1]]; dessinerScan(); });
  $('#bEnvoyer').onclick = envoyerScan;
  apercusDoc();
  $('#nomScan').oninput = (e) => { S.nomScan = e.target.value; sauverScan(); };
  sauverScan();
  $$('[data-pc]').forEach((b) => b.onclick = () => {
    S.pcScan = b.dataset.pc;
    try { localStorage.setItem(PC_SCAN, S.pcScan); } catch {}
    sauverScan();
    $$('[data-pc]').forEach((x) => x.classList.toggle('on', x === b));
    $('#bEnvoyer').disabled = !S.pages.length;
  });
}

// Pages du scan enregistrées sur le téléphone (IndexedDB) à chaque changement : quand l'appareil
// photo s'ouvre, Android (Xiaomi surtout) ferme souvent l'onglet pour libérer de la mémoire ; au retour
// la page se recharge et les pages déjà prises seraient perdues. Effacées à l'envoi ou à l'abandon.
const BD = (() => {
  let p;
  const ouvrir = () => p || (p = new Promise((ok, ko) => {
    const r = indexedDB.open('pp-scan', 1);
    r.onupgradeneeded = () => r.result.createObjectStore('s');
    r.onsuccess = () => ok(r.result); r.onerror = () => ko(r.error);
  }));
  const tx = async (mode, f) => {
    const db = await ouvrir();
    return new Promise((ok, ko) => {
      const t = db.transaction('s', mode); const r = f(t.objectStore('s'));
      t.oncomplete = () => ok(r && r.result); t.onerror = () => ko(t.error); t.onabort = () => ko(t.error);
    });
  };
  return { lire: (k) => tx('readonly', (s) => s.get(k)), ecrire: (k, v) => tx('readwrite', (s) => s.put(v, k)), effacer: (k) => tx('readwrite', (s) => s.delete(k)) };
})();
let sauvegarde = Promise.resolve();
function sauverScan() {
  const v = S.pages.length ? { pages: S.pages.map((p) => ({ blob: p.blob, rot: p.rot, coins: p.coins || null })), pc: S.pcScan || '', nom: S.nomScan || '', doc: S.doc, t: Date.now() } : null;
  sauvegarde = sauvegarde.then(() => (v ? BD.ecrire('scan', v) : BD.effacer('scan'))).catch(() => {});
  return sauvegarde;
}
async function restaurerScan() {
  try {
    const v = await BD.lire('scan');
    if (!v || !v.pages || !v.pages.length || Date.now() - v.t > 2 * 86400000) return false;
    viderPages();
    S.pages = v.pages.map((p) => ({ blob: p.blob, rot: p.rot || 0, coins: p.coins || null, src: URL.createObjectURL(p.blob) }));
    for (const p of S.pages) { try { await majApercu(p); } catch {} }
    S.pcScan = v.pc || ''; S.nomScan = v.nom || ''; S.doc = v.doc !== false;
    return true;
  } catch { return false; }
}
function viderPages() { S.pages.forEach(libererPage); S.pages = []; }

// Photo → image réduite (2000 px au plus), en JPEG
function chargerImage(fichier) {
  return new Promise((resolve, reject) => {
    const url = URL.createObjectURL(fichier);
    const img = new Image();
    img.onload = () => {
      const k = Math.min(1, 2000 / Math.max(img.naturalWidth, img.naturalHeight));
      const cv = document.createElement('canvas');
      cv.width = Math.round(img.naturalWidth * k); cv.height = Math.round(img.naturalHeight * k);
      cv.getContext('2d').drawImage(img, 0, 0, cv.width, cv.height);
      URL.revokeObjectURL(url);
      cv.toBlob((b) => { cv.width = cv.height = 0; b ? resolve(b) : reject(new Error('Image illisible')); }, 'image/jpeg', 0.9);
    };
    img.onerror = () => { URL.revokeObjectURL(url); reject(new Error('Image illisible')); };
    img.src = url;
  });
}

async function ajouterPhotos(fichiers) {
  if (!fichiers || !fichiers.length) return;
  toast(fichiers.length > 1 ? 'Préparation des pages…' : 'Préparation de la page…', 1200);
  for (const f of fichiers) {
    try { const b = await chargerImage(f); S.pages.push({ blob: b, src: URL.createObjectURL(b), rot: 0 }); await sauverScan(); } catch { toast('Une image n’a pas pu être lue.'); }
  }
  dessinerScan();
  window.scrollTo(0, document.body.scrollHeight);
}
// Un champ fichier NEUF à chaque fois : sur iPhone, un champ « appareil photo » déjà utilisé
// ne rouvre souvent plus l'appareil photo à la page suivante.
function choisirPhotos(camera) {
  document.querySelectorAll('input.pp-photo').forEach((x) => x.remove());
  const inp = document.createElement('input');
  inp.type = 'file'; inp.accept = 'image/*'; inp.className = 'pp-photo';
  if (camera) inp.setAttribute('capture', 'environment'); else inp.multiple = true;
  inp.style.cssText = 'position:fixed;left:-1000px;top:0;width:1px;height:1px;opacity:0';
  inp.onchange = () => { const f = [...(inp.files || [])]; inp.remove(); ajouterPhotos(f); };
  document.body.appendChild(inp);
  inp.click();
}

// Page finale : rotation, rognage, et rendu « document » (niveaux de gris, blanc du papier rétabli, contraste)
async function preparerPage(p, doc) { return (await rendrePage(p, doc, 2000)).toDataURL('image/jpeg', doc ? 0.72 : 0.8); }
async function rendrePage(p, doc, taille) {
  const cv = await canvasPage(p, taille);
  const g = cv.getContext('2d');
  if (doc) {
    const d = g.getImageData(0, 0, cv.width, cv.height), px = d.data, n = px.length / 4;
    const lum = new Uint8ClampedArray(n);
    for (let i = 0; i < n; i++) lum[i] = (px[4 * i] * 299 + px[4 * i + 1] * 587 + px[4 * i + 2] * 114) / 1000;
    const gris = effacerOmbres(lum, cv.width, cv.height);
    for (let i = 0; i < n; i++) px[4 * i] = px[4 * i + 1] = px[4 * i + 2] = gris[i];
    g.putImageData(d, 0, 0);
  }
  return cv;
}
// Ombres effacées : chaque point est comparé au papier QUI L'ENTOURE, non à toute la page.
// Le papier est estimé par petits carrés (leur partie claire) ; l'encre et les traits épais sont comblés par les carrés voisins.
function effacerOmbres(lum, W, H) {
  const c = Math.max(5, Math.round(Math.max(W, H) / 125)), w = Math.ceil(W / c), h = Math.ceil(H / c);
  let fond = new Float32Array(w * h);
  const hist = new Uint32Array(256);
  for (let j = 0; j < h; j++) for (let i = 0; i < w; i++) {
    hist.fill(0);
    const x1 = Math.min(W, (i + 1) * c), y1 = Math.min(H, (j + 1) * c);
    let n = 0, v = 255;
    for (let y = j * c; y < y1; y++) for (let x = i * c; x < x1; x++) { hist[lum[y * W + x]]++; n++; }
    for (let s = hist[255]; s < n * 0.15 && v > 0;) s += hist[--v];
    fond[j * w + i] = v;
  }
  // Passe le long des lignes puis des colonnes : f = max, min ou moyenne des r voisins de chaque côté
  const passe = (src, r, f) => {
    let a = src;
    for (const [dx, dy] of [[1, 0], [0, 1]]) {
      const b = new Float32Array(w * h);
      for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
        const l = [];
        for (let k = -r; k <= r; k++) { const X = x + k * dx, Y = y + k * dy; if (X >= 0 && Y >= 0 && X < w && Y < h) l.push(a[Y * w + X]); }
        b[y * w + x] = f(l);
      }
      a = b;
    }
    return a;
  };
  const max = (l) => Math.max(...l), min = (l) => Math.min(...l), moy = (l) => l.reduce((s, v) => s + v, 0) / l.length;
  fond = passe(passe(passe(fond, 3, max), 3, min), 1, moy);
  // Grandes surfaces vraiment sombres (photo, bandeau) : elles restent sombres
  const papier = [...fond].sort((a, b) => a - b)[Math.floor(w * h * 0.95)], plancher = Math.max(24, papier * 0.4);
  const out = new Uint8ClampedArray(W * H), rap = new Uint32Array(256), t = new Uint8ClampedArray(W * H);
  for (let y = 0; y < H; y++) {
    const fy = Math.min(h - 1, Math.max(0, (y + 0.5) / c - 0.5)), j = Math.min(h - 1, Math.floor(fy)), j2 = Math.min(h - 1, j + 1), ty = fy - j;
    for (let x = 0; x < W; x++) {
      const fx = Math.min(w - 1, Math.max(0, (x + 0.5) / c - 0.5)), i = Math.min(w - 1, Math.floor(fx)), i2 = Math.min(w - 1, i + 1), tx = fx - i;
      const b = (fond[j * w + i] * (1 - tx) + fond[j * w + i2] * tx) * (1 - ty) + (fond[j2 * w + i] * (1 - tx) + fond[j2 * w + i2] * tx) * ty;
      const k = y * W + x;
      t[k] = lum[k] / Math.max(plancher, b) * 200; rap[t[k]]++;
    }
  }
  // Encre la plus foncée → noir ; à partir de 80 % du papier voisin → blanc
  let noir = 0;
  for (let s = rap[0]; s < W * H * 0.01 && noir < 255;) s += rap[++noir];
  noir = Math.min(110, Math.max(20, noir));
  const table = new Uint8ClampedArray(256).map((_, v) => { const q = Math.min(1, Math.max(0, (v - noir) / (160 - noir))); return Math.round(255 * Math.pow(q, 1.25)); });
  for (let k = 0; k < out.length; k++) out[k] = table[t[k]];
  return out;
}
// Vignettes : le vrai rendu « document », calculé une fois par page (recalculé après une rotation ou un rognage)
const cleDoc = (p) => p.rot + JSON.stringify(p.coins || 0);
const vueDoc = (p) => (S.doc && p.docUrl && p.docCle === cleDoc(p) ? p.docUrl : '');
let tourDoc = 0;
async function apercusDoc() {
  const tour = ++tourDoc;
  if (!S.doc) return;
  for (const p of [...S.pages]) {
    if (vueDoc(p)) continue;
    const cle = cleDoc(p);
    let b = null;
    try { const cv = await rendrePage(p, true, 700); b = await new Promise((r) => cv.toBlob(r, 'image/jpeg', 0.85)); } catch {}
    if (tour !== tourDoc) return;
    if (!b || !S.pages.includes(p)) continue;
    if (p.docUrl) URL.revokeObjectURL(p.docUrl);
    p.docUrl = URL.createObjectURL(b); p.docCle = cle;
    const im = document.querySelector(`.page img[data-rg="${S.pages.indexOf(p)}"]`);
    if (im && vueDoc(p)) { im.src = p.docUrl; im.className = ''; im.style.cssText = ''; }
  }
}
const libererPage = (p) => { for (const u of [p.src, p.apercu, p.docUrl]) if (u) { try { URL.revokeObjectURL(u); } catch {} } };

// ---------------- Rognage : coins réglables, perspective redressée ----------------
// p.coins = 4 points [x, y] (0..1) dans l'image DÉJÀ tournée de p.rot, dans l'ordre
// haut-gauche, haut-droit, bas-droit, bas-gauche ; null = page entière.
const TOUT = () => [[0, 0], [1, 0], [1, 1], [0, 1]];
const estRogne = (p) => !!p.coins && p.coins.some(([x, y], k) => Math.abs(x - TOUT()[k][0]) > 0.002 || Math.abs(y - TOUT()[k][1]) > 0.002);
// Rotation de 90° (sens horaire) des coins : (x, y) → (1 − y, x), et le haut-gauche devient l'ancien bas-gauche
const tournerCoins = (c) => [c[3], c[0], c[1], c[2]].map(([x, y]) => [1 - y, x]);
function chargerImg(src) {
  return new Promise((ok, ko) => { const i = new Image(); i.onload = () => ok(i); i.onerror = () => ko(new Error('Page illisible')); i.src = src; });
}
// Image tournée de rot degrés (sens horaire), réduite à max px au plus
function tourner(img, rot, max) {
  const k = Math.min(1, (max || 1e9) / Math.max(img.width, img.height));
  const w = Math.round(img.width * k), h = Math.round(img.height * k), droit = rot % 180 === 0;
  const cv = document.createElement('canvas');
  cv.width = droit ? w : h; cv.height = droit ? h : w;
  const g = cv.getContext('2d');
  g.translate(cv.width / 2, cv.height / 2); g.rotate((rot * Math.PI) / 180);
  g.drawImage(img, -w / 2, -h / 2, w, h);
  return cv;
}
// Redresse le quadrilatère « coins » de src en rectangle (homographie carré → quadrilatère, interpolation bilinéaire)
function redresser(src, coins, max) {
  const W0 = src.width, H0 = src.height;
  const p = coins.map(([x, y]) => [x * W0, y * H0]);
  const d = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
  let W = Math.max(d(p[0], p[1]), d(p[3], p[2])), H = Math.max(d(p[0], p[3]), d(p[1], p[2]));
  const k = Math.min(1, (max || 2000) / Math.max(W, H, 1));
  W = Math.max(8, Math.round(W * k)); H = Math.max(8, Math.round(H * k));
  const [[x0, y0], [x1, y1], [x2, y2], [x3, y3]] = p;
  const dx1 = x1 - x2, dx2 = x3 - x2, dy1 = y1 - y2, dy2 = y3 - y2, sx = x0 - x1 + x2 - x3, sy = y0 - y1 + y2 - y3;
  let gg = 0, hh = 0;
  const den = dx1 * dy2 - dx2 * dy1;
  if ((sx || sy) && Math.abs(den) > 1e-9) { gg = (sx * dy2 - dx2 * sy) / den; hh = (dx1 * sy - sx * dy1) / den; }
  const a = x1 - x0 + gg * x1, b = x3 - x0 + hh * x3, c = x0, e = y1 - y0 + gg * y1, f = y3 - y0 + hh * y3, ff = y0;
  const s = src.getContext('2d').getImageData(0, 0, W0, H0).data;
  const cv = document.createElement('canvas'); cv.width = W; cv.height = H;
  const g = cv.getContext('2d'), out = g.createImageData(W, H), o = out.data, l = W0 * 4;
  for (let j = 0; j < H; j++) {
    const v = (j + 0.5) / H;
    for (let i = 0; i < W; i++) {
      const u = (i + 0.5) / W, w = gg * u + hh * v + 1;
      let fx = (a * u + b * v + c) / w - 0.5, fy = (e * u + f * v + ff) / w - 0.5;
      fx = fx < 0 ? 0 : fx > W0 - 1.001 ? W0 - 1.001 : fx; fy = fy < 0 ? 0 : fy > H0 - 1.001 ? H0 - 1.001 : fy;
      const xi = fx | 0, yi = fy | 0, ax = fx - xi, ay = fy - yi;
      const i00 = yi * l + xi * 4, i01 = i00 + l, q = (j * W + i) * 4;
      for (let k2 = 0; k2 < 3; k2++) {
        const h0 = s[i00 + k2] + (s[i00 + 4 + k2] - s[i00 + k2]) * ax, h1 = s[i01 + k2] + (s[i01 + 4 + k2] - s[i01 + k2]) * ax;
        o[q + k2] = h0 + (h1 - h0) * ay;
      }
      o[q + 3] = 255;
    }
  }
  g.putImageData(out, 0, 0);
  return cv;
}
// Page tournée puis rognée, max px au plus
async function canvasPage(p, max) {
  const cv = tourner(await chargerImg(p.src), p.rot, max);
  return estRogne(p) ? redresser(cv, p.coins, max) : cv;
}
// Vignette de la page rognée (les pages non rognées affichent la photo, tournée en CSS)
async function majApercu(p) {
  if (p.apercu) { URL.revokeObjectURL(p.apercu); p.apercu = ''; }
  if (!estRogne(p)) return;
  const cv = await canvasPage(p, 700);
  const b = await new Promise((r) => cv.toBlob(r, 'image/jpeg', 0.85));
  if (b) p.apercu = URL.createObjectURL(b);
}

// Écran de rognage : on fait glisser chaque coin (le point suit le doigt sans sauter dessous) ;
// une loupe montre la zone du coin, placée dans le coin de l'écran OPPOSÉ pour que le doigt ne la cache pas.
async function rogner(i) {
  const p = S.pages[i];
  if (!p || document.querySelector('.rognage')) return;
  let src;
  try { src = tourner(await chargerImg(p.src), p.rot, 2000); } catch { return toast('Page illisible'); }
  let coins = (p.coins || TOUT()).map((c) => c.slice());
  const ov = document.createElement('div');
  ov.className = 'rognage';
  ov.innerHTML = `<div class="rg-haut"><b>Rogner la page ${i + 1}</b><span>Placez chaque rond sur un coin du document</span></div>
    <div class="rg-zone"><canvas class="rg-cv"></canvas><canvas class="rg-loupe" hidden></canvas></div>
    <div class="rg-bas"><button class="btn" data-a="tout">Page entière</button><button class="btn" data-a="non">Annuler</button><button class="btn primary" data-a="oui">Valider</button></div>`;
  document.body.appendChild(ov);
  document.body.classList.add('sans-defil');
  const zone = ov.querySelector('.rg-zone'), cv = ov.querySelector('.rg-cv'), lp = ov.querySelector('.rg-loupe');
  const MARGE = 26, LOUPE = 140, ZOOM = 3.5, PRISE = 48;
  let geo = null, dpr = 1, actif = -1, decal = [0, 0];
  const ecran = ([x, y]) => [geo.x + x * geo.w, geo.y + y * geo.h];
  const trace = (g, q) => { g.beginPath(); g.moveTo(q[0][0], q[0][1]); for (let k = 1; k < 4; k++) g.lineTo(q[k][0], q[k][1]); g.closePath(); };
  function dessiner() {
    const g = cv.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, cv.width, cv.height);
    g.drawImage(src, geo.x, geo.y, geo.w, geo.h);
    const q = coins.map(ecran);
    g.beginPath(); g.rect(geo.x, geo.y, geo.w, geo.h);
    g.moveTo(q[0][0], q[0][1]); for (let k = 1; k < 4; k++) g.lineTo(q[k][0], q[k][1]); g.closePath();
    g.fillStyle = 'rgba(0,0,0,.55)'; g.fill('evenodd');
    trace(g, q); g.lineWidth = 2; g.strokeStyle = '#4fc3f7'; g.stroke();
    q.forEach(([x, y], k) => {
      g.beginPath(); g.arc(x, y, k === actif ? 17 : 13, 0, 2 * Math.PI);
      g.fillStyle = k === actif ? 'rgba(79,195,247,.25)' : 'rgba(255,255,255,.3)'; g.fill();
      g.lineWidth = 3; g.strokeStyle = '#4fc3f7'; g.stroke();
    });
    if (actif >= 0) loupe();
  }
  function loupe() {
    const g = lp.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.fillStyle = '#333'; g.fillRect(0, 0, LOUPE, LOUPE);
    const k = (geo.w / src.width) * ZOOM, cx = coins[actif][0] * src.width, cy = coins[actif][1] * src.height, m = LOUPE / 2;
    g.save(); g.translate(m, m); g.scale(k, k); g.translate(-cx, -cy); g.drawImage(src, 0, 0); g.restore();
    trace(g, coins.map(([x, y]) => [m + (x * src.width - cx) * k, m + (y * src.height - cy) * k]));
    g.lineWidth = 1.5; g.strokeStyle = '#4fc3f7'; g.stroke();
    g.beginPath(); g.moveTo(m - 14, m); g.lineTo(m - 4, m); g.moveTo(m + 4, m); g.lineTo(m + 14, m);
    g.moveTo(m, m - 14); g.lineTo(m, m - 4); g.moveTo(m, m + 4); g.lineTo(m, m + 14);
    g.lineWidth = 2; g.strokeStyle = '#ff5252'; g.stroke();
  }
  function placer() {
    dpr = window.devicePixelRatio || 1;
    const W = zone.clientWidth, H = zone.clientHeight;
    const k = Math.min((W - 2 * MARGE) / src.width, (H - 2 * MARGE) / src.height);
    geo = { w: src.width * k, h: src.height * k }; geo.x = (W - geo.w) / 2; geo.y = (H - geo.h) / 2;
    cv.width = Math.round(W * dpr); cv.height = Math.round(H * dpr); cv.style.width = W + 'px'; cv.style.height = H + 'px';
    lp.width = lp.height = Math.round(LOUPE * dpr); lp.style.width = lp.style.height = LOUPE + 'px';
    dessiner();
  }
  const pos = (e) => { const r = cv.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
  cv.addEventListener('pointerdown', (e) => {
    if (actif >= 0) return;
    const [px, py] = pos(e);
    let meilleur = -1, dist = PRISE;
    coins.map(ecran).forEach(([x, y], k) => { const d = Math.hypot(x - px, y - py); if (d < dist) { dist = d; meilleur = k; } });
    if (meilleur < 0) return;
    actif = meilleur;
    const [hx, hy] = ecran(coins[actif]); decal = [hx - px, hy - py];
    // Loupe dans le coin de l'écran opposé au coin saisi (choisi au départ : elle ne saute pas pendant le geste)
    const [nx, ny] = coins[actif], gauche = nx >= 0.5, haut = ny >= 0.5;
    lp.style.left = gauche ? '10px' : ''; lp.style.right = gauche ? '' : '10px';
    lp.style.top = haut ? '10px' : ''; lp.style.bottom = haut ? '' : '10px';
    lp.hidden = false;
    try { cv.setPointerCapture(e.pointerId); } catch {}
    e.preventDefault();
    dessiner();
  });
  cv.addEventListener('pointermove', (e) => {
    if (actif < 0) return;
    const [px, py] = pos(e), lim = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
    coins[actif] = [lim((px + decal[0] - geo.x) / geo.w), lim((py + decal[1] - geo.y) / geo.h)];
    e.preventDefault();
    dessiner();
  });
  const lacher = () => { if (actif < 0) return; actif = -1; lp.hidden = true; dessiner(); };
  cv.addEventListener('pointerup', lacher);
  cv.addEventListener('pointercancel', lacher);
  const fermer = () => { window.removeEventListener('resize', placer); ov.remove(); document.body.classList.remove('sans-defil'); };
  ov.querySelector('[data-a="tout"]').onclick = () => { coins = TOUT(); dessiner(); };
  ov.querySelector('[data-a="non"]').onclick = fermer;
  ov.querySelector('[data-a="oui"]').onclick = async (e) => {
    e.target.disabled = true;
    p.coins = coins;
    if (!estRogne(p)) p.coins = null;
    try { await majApercu(p); } catch {}
    fermer();
    sauverScan();
    dessinerScan();
  };
  window.addEventListener('resize', placer);
  placer();
}


async function envoyerScan() {
  const n = S.pages.length;
  const pc = (S.etat.appareils || []).find((a) => a.id === S.pcScan);
  $('#ecran').innerHTML = `<div class="centre"><div class="gros">📤</div><p><b>Envoi au PC…</b></p><p class="muted small" id="etape">Préparation des pages</p>
    <div class="barre-prog"><div id="prog"></div></div></div>`;
  $('#retour').hidden = true;
  S.scanEnvoi = true; Eveil.maj();
  try {
    const pages = [];
    for (let i = 0; i < n; i++) { $('#etape').textContent = `Préparation de la page ${i + 1} sur ${n}`; pages.push(await preparerPage(S.pages[i], S.doc)); $('#prog').style.width = ((i + 1) / n) * 30 + '%'; }
    $('#etape').textContent = 'Envoi';
    const corps = JSON.stringify({ dest: S.pcScan, nom: (S.nomScan || '').trim(), pages });
    const r = await posterFichier('/api/scan', corps, 'application/json', (f, t) => { $('#prog').style.width = 30 + (f / t) * 65 + '%'; });
    $('#prog').style.width = '100%';
    viderPages(); sauverScan();
    S.scanEnvoye = true;
    entete('Document envoyé');
    $('#ecran').innerHTML = `<div class="centre"><div class="gros">✅</div><p><b>PDF créé sur « ${esc(r.pc || (pc && pc.nom) || 'le PC')} »</b></p>
        <p class="muted small">${esc(r.fichier || '')}<br>${n} page${n > 1 ? 's' : ''} — rien n’a été gardé sur ce téléphone.</p></div>
      <button class="btn primary large" id="fin">Terminé</button>
      <button class="btn large" id="encore" style="margin-top:10px">Scanner un autre document</button>`;
    $('#fin').onclick = async () => { S.pile = []; await charger(); aller(accueil); };
    $('#encore').onclick = () => { S.nomScan = ''; S.pile.pop(); aller(ecranScan); };
  } catch (e) {
    $('#retour').hidden = false;
    dessinerScan();
    $('#ecran').insertAdjacentHTML('afterbegin', `<div class="notice err"><b>Envoi impossible :</b> ${esc(e.reseau ? 'connexion coupée (Wi-Fi de la maison ? PC allumé ? Passe-Plat doit rester affiché pendant l’envoi)' : e.message)}<br>Les pages sont toujours là : réessayez.</div>`);
  } finally {
    S.scanEnvoi = false; Eveil.maj();
  }
}

demarrer();
