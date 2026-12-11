// Passe-Plat — application du téléphone (servie par un PC de la maison, installable sur l'écran d'accueil).
//  - Recevoir : fichiers envoyés à ce téléphone (gardés par un PC jusqu'à leur récupération).
//  - Envoyer : vers un PC ou un autre téléphone du même identifiant. Les fichiers partent en flux
//    (aucune limite de taille ; rien n'est chargé en mémoire).
//  - Scanner : pages photographiées → PDF créé sur le PC choisi.
'use strict';

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const IOS = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
const ANDROID = /Android/.test(navigator.userAgent);

const S = { etat: null, pile: [], pages: [], doc: true, file: [], envoiEnCours: null, retires: new Set() };

function taille(n) {
  n = Number(n) || 0;
  if (n < 1024) return n + ' o';
  if (n < 1048576) return Math.round(n / 1024) + ' Ko';
  if (n < 1073741824) return (n / 1048576).toLocaleString('fr-FR', { maximumFractionDigits: n < 10485760 ? 1 : 0 }) + ' Mo';
  return (n / 1073741824).toLocaleString('fr-FR', { maximumFractionDigits: 1 }) + ' Go';
}

// ---------------- Identité de ce téléphone ----------------
// Gardée dans le stockage local ET dans l'adresse (?u=…&d=…&n=…) : sur iPhone, l'appli ajoutée à
// l'écran d'accueil a son propre stockage, séparé de Safari ; l'adresse enregistrée contient l'identité.
const K = { u: 'pp-ident', d: 'pp-appareil', n: 'pp-nom' };
function lire(k) {
  const q = new URLSearchParams(location.search).get(k);
  let v = '';
  try { v = localStorage.getItem(K[k]) || ''; } catch {}
  return v || q || '';
}
function moi() { return { u: lire('u'), d: lire('d'), n: lire('n') }; }
function enregistrerMoi(u, d, n) {
  try { localStorage.setItem(K.u, u); localStorage.setItem(K.d, d); localStorage.setItem(K.n, n); } catch {}
  history.replaceState(null, '', location.pathname + '?u=' + encodeURIComponent(u) + '&d=' + encodeURIComponent(d) + '&n=' + encodeURIComponent(n));
}
function nouvelId() {
  const a = new Uint8Array(8);
  (crypto && crypto.getRandomValues ? crypto.getRandomValues(a) : a.forEach((_, i) => { a[i] = Math.random() * 256; }));
  return [...a].map((x) => x.toString(16).padStart(2, '0')).join('');
}
const entetes = () => { const m = moi(); return { 'X-PP-User': encodeURIComponent(m.u), 'X-PP-Device': m.d, 'X-PP-Nom': encodeURIComponent(m.n) }; };
const qMoi = () => { const m = moi(); return 'u=' + encodeURIComponent(m.u) + '&d=' + encodeURIComponent(m.d) + '&n=' + encodeURIComponent(m.n); };

// ---------------- Réseau ----------------
async function api(chemin, opts = {}) {
  let r;
  try { r = await fetch(chemin, { ...opts, headers: { 'Content-Type': 'application/json', ...entetes(), ...(opts.headers || {}) } }); }
  catch { throw Object.assign(new Error('Passe-Plat injoignable'), { reseau: true }); }
  let d = {};
  try { d = await r.json(); } catch {}
  if (!r.ok || d.err) throw new Error(d.err || 'Erreur ' + r.status);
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
      if (x.status !== 200 || d.err) return reject(new Error(d.err || 'Erreur ' + x.status));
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
function aller(ecran, ...args) { S.pile.push([ecran, args]); ecran(...args); window.scrollTo(0, 0); }
function retour() {
  if (S.pile.length > 1) S.pile.pop();
  const [ecran, args] = S.pile[S.pile.length - 1] || [accueil, []];
  ecran(...args);
}
const haut = () => (S.pile[S.pile.length - 1] || [null])[0];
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
  if (!m.u || !m.d) return ecranInscription();
  enregistrerMoi(m.u, m.d, m.n);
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
    return true;
  } catch (e) {
    if (!S.etat) ecranInjoignable(e);
    return false;
  }
}

// Actualisation régulière tant que l'appli est affichée
setInterval(async () => {
  if (document.visibilityState !== 'visible' || !S.etat) return;
  if (await charger()) majAccueil();
}, 3000);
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

// ---------------- Inscription / réglages ----------------
function nomParDefaut() { return IOS ? (/iPad/.test(navigator.userAgent) ? 'iPad' : 'iPhone') : ANDROID ? 'Téléphone Android' : 'Téléphone'; }

function formulaireIdentite(bouton) {
  const m = moi();
  return `
    <label class="lib">Votre identifiant</label>
    <input class="champ" id="ident" value="${esc(m.u)}" maxlength="40" autocomplete="off" autocapitalize="none" placeholder="ex. votre prénom">
    <p class="small muted" style="margin-top:0">Le même que sur vos PC : vous ne voyez que vos appareils.</p>
    <label class="lib">Nom de ce téléphone</label>
    <input class="champ" id="nomTel" value="${esc(m.n || nomParDefaut())}" maxlength="40" autocomplete="off">
    <button class="btn primary large" id="valider">${bouton}</button>`;
}

function lireFormulaire() {
  const u = $('#ident').value.trim(), n = $('#nomTel').value.trim() || nomParDefaut();
  if (!u) { toast('Indiquez votre identifiant.'); return null; }
  return { u, n };
}

function ecranInscription() {
  entete('Bienvenue');
  $('#ecran').innerHTML = `<div class="centre"><img src="icon-192.png" class="logo" alt=""></div>
    <p>Passe-Plat échange des fichiers entre vos PC et vos téléphones à la maison, et sert de scanner pour vos PC.</p>
    ${formulaireIdentite('Continuer')}`;
  $('#valider').onclick = () => {
    const f = lireFormulaire();
    if (!f) return;
    enregistrerMoi(f.u, moi().d || nouvelId(), f.n);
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
    <p class="small muted" style="margin-top:22px">Connecté via le PC « ${esc(e.passerelle || '?')} » · version ${esc(e.version || '?')}</p>
    ${navigator.standalone || matchMedia('(display-mode: standalone)').matches ? '' : '<button class="btn large" id="installer">Ajouter à l’écran d’accueil</button>'}`;
  $('#valider').onclick = async () => {
    const f = lireFormulaire();
    if (!f) return;
    enregistrerMoi(f.u, moi().d, f.n);
    S.etat = null;
    toast('Enregistré.');
    await demarrer();
  };
  const i = $('#installer'); if (i) i.onclick = ecranInstaller;
}

// ---------------- Accueil ----------------
function accueil() {
  const m = moi();
  entete('Passe-Plat', m.n + ' · ' + m.u, false, true);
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
      : `<div class="vide">Aucun autre appareil avec l’identifiant « ${esc(m.u)} ».<br><span class="small">Installez Passe-Plat sur vos PC avec ce même identifiant.</span></div>`}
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
  const dl = `<a class="btn ${img || vid ? '' : 'primary'}" href="${esc(urlFichier(x, true))}" ${ANDROID ? 'download="' + esc(x.nom) + '"' : 'target="_blank" rel="noopener"'}>⬇ Télécharger</a>`;
  return `<div class="recu ${pret ? 'fait' : ''}">
    <div class="l1">${img ? '🖼' : vid ? '🎬' : '📄'} ${esc(x.nom)}</div>
    <div class="l2">de ${esc(x.deNom)} · ${taille(x.taille)}${pret ? ' · <b>récupéré</b>' : ''}</div>
    <div class="actions">
      ${img ? `<button class="btn primary" data-voir="${esc(x.id)}">Voir / enregistrer</button>` : ''}
      ${vid ? `<a class="btn primary" href="${esc(urlFichier(x, false))}" target="_blank" rel="noopener">▶ Ouvrir</a>` : ''}
      ${dl}
      <button class="mini" data-retirer="${esc(x.id)}" aria-label="Retirer">✕</button>
    </div>
    ${vid && IOS ? '<p class="small muted">Vidéo : ouvrez-la puis touchez Partager › « Enregistrer la vidéo ».</p>' : ''}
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

// ---------------- Envoi de fichiers ----------------
function choisirAEnvoyer(dest) {
  if (!dest) return;
  document.querySelectorAll('input.pp-fichier').forEach((x) => x.remove());
  const inp = document.createElement('input');
  inp.type = 'file'; inp.multiple = true; inp.className = 'pp-fichier';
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
  if (!t) { S.envoiEnCours = null; dessinerEnvois(); return; }
  S.envoiEnCours = t;
  t.etat = 'envoi';
  dessinerEnvois();
  const url = '/api/envoyer?dest=' + encodeURIComponent(t.dest.id) + '&destType=' + t.dest.type + '&destNom=' + encodeURIComponent(t.dest.nom) + '&nom=' + encodeURIComponent(t.nom || t.f.name || 'fichier');
  try {
    const r = await posterFichier(url, t.f, t.f.type, (n) => { t.fait = n; majProgres(t); });
    t.etat = 'ok';
    t.info = r.attente ? (t.dest.type === 'pc' ? 'gardé jusqu’à ce que le PC soit allumé' : 'prêt, à récupérer sur ' + t.dest.nom) : 'reçu sur ' + (r.pc || t.dest.nom);
  } catch (e) {
    t.etat = e.annule ? 'annule' : 'erreur';
    t.info = e.reseau ? 'connexion coupée (gardez Passe-Plat ouvert et l’écran allumé pendant l’envoi)' : e.message;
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
    ${fini ? '' : '<p class="small muted" style="margin:0 0 6px">Gardez Passe-Plat ouvert et l’écran allumé jusqu’à la fin.</p>'}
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
        <div class="vue"><img src="${p.src}" class="${S.doc ? 'doc' : ''}" style="transform:rotate(${p.rot}deg)${p.rot % 180 ? ';max-width:160px;max-height:130px' : ''}" alt=""></div>
        <div class="outils">
          <button data-g="${i}" aria-label="Vers la gauche" ${i ? '' : 'disabled'}>◀</button>
          <button data-r="${i}" aria-label="Pivoter">↻</button>
          <button data-x="${i}" aria-label="Supprimer">🗑</button>
        </div></div>`).join('')}</div>`
      : `<div class="vide">Photographiez chaque page du document, dans l’ordre.<br><span class="small">Posez la feuille à plat, bien éclairée, en remplissant l’écran.</span></div>`}
    <div class="pied"><button class="btn primary large" id="bEnvoyer" ${S.pages.length && S.pcScan ? '' : 'disabled'}>Envoyer au PC${S.pages.length ? ` (${S.pages.length} page${S.pages.length > 1 ? 's' : ''})` : ''}</button></div>`;
  $('#bPhoto').onclick = () => choisirPhotos(true);
  $('#bPhotos').onclick = () => choisirPhotos(false);
  $('#doc').onchange = (e) => { S.doc = e.target.checked; dessinerScan(); };
  $$('[data-r]').forEach((b) => b.onclick = () => { const p = S.pages[+b.dataset.r]; p.rot = (p.rot + 90) % 360; dessinerScan(); });
  $$('[data-x]').forEach((b) => b.onclick = () => { if (confirm('Supprimer la page ' + (+b.dataset.x + 1) + ' ?')) { S.pages.splice(+b.dataset.x, 1); dessinerScan(); } });
  $$('[data-g]').forEach((b) => b.onclick = () => { const i = +b.dataset.g; [S.pages[i - 1], S.pages[i]] = [S.pages[i], S.pages[i - 1]]; dessinerScan(); });
  $('#bEnvoyer').onclick = envoyerScan;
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
  const v = S.pages.length ? { pages: S.pages.map((p) => ({ blob: p.blob, rot: p.rot })), pc: S.pcScan || '', nom: S.nomScan || '', doc: S.doc, t: Date.now() } : null;
  sauvegarde = sauvegarde.then(() => (v ? BD.ecrire('scan', v) : BD.effacer('scan'))).catch(() => {});
  return sauvegarde;
}
async function restaurerScan() {
  try {
    const v = await BD.lire('scan');
    if (!v || !v.pages || !v.pages.length || Date.now() - v.t > 2 * 86400000) return false;
    viderPages();
    S.pages = v.pages.map((p) => ({ blob: p.blob, rot: p.rot || 0, src: URL.createObjectURL(p.blob) }));
    S.pcScan = v.pc || ''; S.nomScan = v.nom || ''; S.doc = v.doc !== false;
    return true;
  } catch { return false; }
}
function viderPages() { S.pages.forEach((p) => { try { URL.revokeObjectURL(p.src); } catch {} }); S.pages = []; }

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

// Page finale : rotation, et rendu « document » (niveaux de gris, blanc du papier rétabli, contraste)
function preparerPage(p, doc) {
  return new Promise((resolve, reject) => {
    const img = new Image();
    img.onload = () => {
      const droit = p.rot % 180 === 0;
      const cv = document.createElement('canvas');
      cv.width = droit ? img.width : img.height; cv.height = droit ? img.height : img.width;
      const g = cv.getContext('2d');
      g.translate(cv.width / 2, cv.height / 2); g.rotate((p.rot * Math.PI) / 180);
      g.drawImage(img, -img.width / 2, -img.height / 2);
      if (doc) {
        const d = g.getImageData(0, 0, cv.width, cv.height), px = d.data, n = px.length / 4;
        const lum = new Uint8ClampedArray(n), hist = new Uint32Array(256);
        for (let i = 0; i < n; i++) { const v = (px[4 * i] * 299 + px[4 * i + 1] * 587 + px[4 * i + 2] * 114) / 1000; lum[i] = v; hist[lum[i]]++; }
        const seuil = (q) => { let s = 0; for (let v = 0; v < 256; v++) { s += hist[v]; if (s >= q * n) return v; } return 255; };
        const bas = seuil(0.02), hautS = Math.max(bas + 30, seuil(0.80));
        for (let i = 0; i < n; i++) {
          let v = (lum[i] - bas) / (hautS - bas); v = v <= 0 ? 0 : v >= 1 ? 1 : Math.pow(v, 1.4);
          px[4 * i] = px[4 * i + 1] = px[4 * i + 2] = Math.round(v * 255);
        }
        g.putImageData(d, 0, 0);
      }
      resolve(cv.toDataURL('image/jpeg', doc ? 0.72 : 0.8));
    };
    img.onerror = () => reject(new Error('Page illisible'));
    img.src = p.src;
  });
}

async function envoyerScan() {
  const n = S.pages.length;
  const pc = (S.etat.appareils || []).find((a) => a.id === S.pcScan);
  $('#ecran').innerHTML = `<div class="centre"><div class="gros">📤</div><p><b>Envoi au PC…</b></p><p class="muted small" id="etape">Préparation des pages</p>
    <div class="barre-prog"><div id="prog"></div></div></div>`;
  $('#retour').hidden = true;
  try {
    const pages = [];
    for (let i = 0; i < n; i++) { $('#etape').textContent = `Préparation de la page ${i + 1} sur ${n}`; pages.push(await preparerPage(S.pages[i], S.doc)); $('#prog').style.width = ((i + 1) / n) * 30 + '%'; }
    $('#etape').textContent = 'Envoi';
    const corps = JSON.stringify({ dest: S.pcScan, nom: (S.nomScan || '').trim(), pages });
    const r = await posterFichier('/api/scan', corps, 'application/json', (f, t) => { $('#prog').style.width = 30 + (f / t) * 65 + '%'; });
    $('#prog').style.width = '100%';
    viderPages(); sauverScan();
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
    $('#ecran').insertAdjacentHTML('afterbegin', `<div class="notice err"><b>Envoi impossible :</b> ${esc(e.reseau ? 'connexion coupée (Wi-Fi de la maison ? PC allumé ?)' : e.message)}<br>Les pages sont toujours là : réessayez.</div>`);
  }
}

demarrer();
