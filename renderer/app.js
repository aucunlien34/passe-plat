// Passe-Plat — interface du PC
'use strict';

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const api = window.api.call;

const S = { vue: 'appareils', info: null, annuaire: null, envois: null, reseaux: null, receptions: new Map(), scanAttente: false };

function taille(n) {
  n = Number(n) || 0;
  if (n < 1024) return n + ' o';
  if (n < 1048576) return Math.round(n / 1024) + ' Ko';
  if (n < 1073741824) return (n / 1048576).toLocaleString('fr-FR', { maximumFractionDigits: n < 10485760 ? 1 : 0 }) + ' Mo';
  return (n / 1073741824).toLocaleString('fr-FR', { maximumFractionDigits: 1 }) + ' Go';
}
function quand(iso) {
  const d = new Date(iso);
  if (isNaN(d)) return '';
  const auj = new Date();
  const h = d.toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
  if (d.toDateString() === auj.toDateString()) return "aujourd'hui " + h;
  const hier = new Date(auj); hier.setDate(auj.getDate() - 1);
  if (d.toDateString() === hier.toDateString()) return 'hier ' + h;
  return d.toLocaleDateString('fr-FR', { day: 'numeric', month: 'short' }) + ' ' + h;
}
function toast(msg, type = '', ms = 3500) {
  const t = document.createElement('div');
  t.className = 'toast ' + type;
  t.textContent = msg;
  $('#toasts').appendChild(t);
  setTimeout(() => t.remove(), ms);
}
const icone = (a) => (a.type === 'pc' ? '💻' : '📱');

// ---------------------------------------------------------------- navigation
function aller(vue) {
  S.vue = vue;
  $$('#nav button').forEach((b) => b.classList.toggle('on', b.dataset.nav === vue));
  dessiner();
}
$$('[data-nav]').forEach((b) => b.onclick = () => { if (S.info && S.info.configure) aller(b.dataset.nav); });

function dessiner() {
  if (!S.info) return;
  if (!S.info.configure) return ecranBienvenue();
  $('#nav').hidden = false;
  $('#compte').hidden = false;
  $('#compte').textContent = '💻 ' + S.info.nomPc;
  $('#compte').title = 'Nom de ce PC, tel que les autres appareils le voient';
  ({ appareils: vueAppareils, activite: vueActivite, telephone: vueTelephone, parametres: vueParametres }[S.vue] || vueAppareils)();
  bandeau();
}

function bandeau() {
  const e = (S.info.erreurs || []);
  const r = S.reseaux;
  const inconnus = r ? r.reseaux.filter((x) => x.connecte && x.etat === 'attente') : [];
  const refuses = r && !r.connecteOk && !r.connecteAttente ? r.reseaux.filter((x) => x.connecte && x.etat === 'non') : [];
  $('#bandeau').innerHTML = (e.length ? `<div class="notice err">${e.map(esc).join('<br>')}</div>` : '')
    + inconnus.map((x) => `<div class="notice reseau"><span><b>Nouveau réseau : ${esc(x.nom)}</b><br>Passe-Plat y reste <b>invisible</b> (téléphones et autres PC ne le voient pas) tant que vous ne l’avez pas autorisé.
      Autorisez uniquement le réseau de la maison, jamais celui d’un hôtel, d’une gare ou d’un lieu public.</span>
      <span class="boutons"><button class="btn primaire petit" data-reseau-ok="${esc(x.cle)}">C’est le réseau de la maison : autoriser</button> <button class="btn petit" data-reseau-non="${esc(x.cle)}">Rester invisible</button></span></div>`).join('')
    + refuses.map((x) => `<div class="notice">Passe-Plat est invisible sur ce réseau (${esc(x.nom)}). <a href="#" data-reseau-ok="${esc(x.cle)}">Autoriser ce réseau</a></div>`).join('');
  $$('[data-reseau-ok]', $('#bandeau')).forEach((b) => b.onclick = (ev) => { ev.preventDefault(); choisirReseau(b.dataset.reseauOk, true); });
  $$('[data-reseau-non]', $('#bandeau')).forEach((b) => b.onclick = () => choisirReseau(b.dataset.reseauNon, false));
}

async function chargerReseaux() {
  try { S.reseaux = await api('reseaux'); } catch (e) { console.warn(e); }
}
async function choisirReseau(cle, ok) {
  try {
    S.reseaux = await api('reseau:choisir', { cle, ok });
    await chargerInfo();
    toast(ok ? 'Réseau autorisé : les appareils de la maison voient ce PC.' : 'Passe-Plat reste invisible sur ce réseau.', 'ok');
    dessiner();
  } catch (e) { toast(e.message, 'err'); }
}
async function majReseaux() {
  await Promise.all([chargerReseaux(), chargerInfo()]);
  if (!S.info || !S.info.configure) return;
  const saisie = document.activeElement && document.activeElement.tagName === 'INPUT';
  if ((S.vue === 'parametres' || S.vue === 'telephone') && !saisie) dessiner(); else bandeau();
}
window.addEventListener('pp:reseau', majReseaux);
window.addEventListener('pp:reseaux', majReseaux);

// ---------------------------------------------------------------- chargement
async function chargerInfo() { S.info = await api('app:info'); }
async function chargerAnnuaire() {
  try { S.annuaire = await api('appareils'); } catch (e) { console.warn(e); }
}
async function chargerEnvois() {
  try { S.envois = await api('envois'); } catch (e) { console.warn(e); }
}

let rafraichEnCours = false;
async function rafraichir() {
  if (rafraichEnCours || !S.info || !S.info.configure) return;
  rafraichEnCours = true;
  try {
    const avant = JSON.stringify(S.reseaux);
    await Promise.all([chargerAnnuaire(), chargerEnvois(), chargerReseaux()]);
    if (JSON.stringify(S.reseaux) !== avant) bandeau();
    if (S.vue === 'appareils') majAppareils();
    if (S.vue === 'activite') vueActivite();
  } finally { rafraichEnCours = false; }
}
setInterval(() => { if (document.visibilityState === 'visible') rafraichir(); }, 3000);
window.addEventListener('pp:etat', () => rafraichir());
// Ce PC a été renommé (ici ou depuis un autre appareil)
window.addEventListener('pp:nom', async () => {
  await chargerInfo();
  $('#compte').textContent = '💻 ' + S.info.nomPc;
  if (S.vue === 'parametres' && $('#nomPc') && document.activeElement !== $('#nomPc')) $('#nomPc').value = S.info.nomPc;
});

// ---------------------------------------------------------------- bienvenue
function ecranBienvenue() {
  $('#nav').hidden = true; $('#compte').hidden = true;
  $('#main').innerHTML = `
    <section class="carte bienvenue">
      <h1>Bienvenue dans Passe-Plat</h1>
      <p>Passe-Plat envoie des fichiers entre tous les PC et téléphones de la maison qui ont Passe-Plat, sur le même Wi-Fi, et transforme un téléphone en scanner pour les PC.</p>
      <label class="champ"><span>Nom de ce PC</span>
        <input id="nomPc" maxlength="40" value="${esc(S.info.nomPc)}" placeholder="ex. PC de Marion" autocomplete="off"></label>
      <p class="aide">C’est ce nom que les autres appareils verront : choisissez-le parlant (ex. « PC du salon », « Portable de Marion »).</p>
      <label class="champ"><span>Code famille (facultatif, recommandé)</span>
        <input id="code" maxlength="40" value="${esc(S.info.code || '')}" placeholder="ex. un mot connu de toute la famille" autocomplete="off"></label>
      <p class="aide">Le même code sur tous les PC de la maison ; il sera demandé une fois sur chaque téléphone. Sans ce code, un appareil du Wi-Fi (invité, voisin…) ne voit pas vos PC.</p>
      <label class="case"><input type="checkbox" id="auto" checked> Lancer Passe-Plat avec Windows (discrètement, pour recevoir les fichiers)</label>
      <label class="case"><input type="checkbox" id="lnk" checked> Créer un raccourci sur le Bureau et dans le menu Démarrer</label>
      <div class="actions"><button class="btn primaire" id="ok">Commencer</button></div>
    </section>`;
  setTimeout(() => $('#nomPc').select(), 50);
  const valider = async () => {
    try {
      const code = $('#code').value;
      S.info = await api('config:save', { nomPc: $('#nomPc').value, demarrageAuto: $('#auto').checked });
      if (code.trim()) S.info = await api('code:save', { code });
      if ($('#lnk').checked) { try { await api('app:raccourcis'); } catch (e) { toast('Raccourcis non créés : ' + e.message, 'err'); } }
      aller('appareils');
      rafraichir();
    } catch (e) { toast(e.message, 'err'); }
  };
  $('#ok').onclick = valider;
  $('#nomPc').onkeydown = (e) => { if (e.key === 'Enter') valider(); };
}

// ---------------------------------------------------------------- appareils
function vueAppareils() {
  $('#main').innerHTML = `
    <div class="entete-vue">
      <h1>Appareils</h1>
      <button class="btn" id="bScan">📷 Scanner avec mon téléphone</button>
    </div>
    <div id="scanZone"></div>
    <div id="grille" class="grille"><div class="vide">Recherche des appareils…</div></div>
    <div id="enCours"></div>`;
  $('#bScan').onclick = () => demanderScan(true);
  majAppareils();
}

function majAppareils() {
  if (S.vue !== 'appareils' || !$('#grille')) return;
  const a = S.annuaire;
  const autres = a ? a.appareils.filter((x) => !x.moi) : null;
  const grille = $('#grille');
  if (autres) {
    // Pendant un glisser-déposer, on ne redessine pas les cartes
    if (!document.body.classList.contains('glisse') && !S.renommage) {
      grille.innerHTML = autres.length ? autres.map(carte).join('') : `
        <div class="vide">
          <p><b>Aucun autre appareil pour l'instant.</b></p>
          <p>Installez Passe-Plat sur les autres PC de la maison (même Wi-Fi),
          et <a href="#" id="lienTel">ajoutez les téléphones</a>.</p>
        </div>`;
      $$('.appareil', grille).forEach(brancherCarte);
      const l = $('#lienTel'); if (l) l.onclick = (e) => { e.preventDefault(); aller('telephone'); };
    }
  }
  // Scan en attente
  $('#scanZone').innerHTML = S.info.scanActif || S.scanAttente ? `
    <div class="notice scan"><b>📷 En attente du scan…</b> Ouvrez Passe-Plat sur votre téléphone : la demande s'affiche en haut de l'écran.
      Le PDF s'ouvrira ici dès qu'il sera arrivé. <button class="btn petit" id="annulerScan">Annuler</button></div>` : '';
  const b = $('#annulerScan'); if (b) b.onclick = () => demanderScan(false);
  dessinerEnCours($('#enCours'));
}

function carte(x) {
  const n = (S.envois ? S.envois.boite : []).filter((e) => e.dest === x.id).length;
  return `<div class="appareil ${x.enLigne ? 'en-ligne' : 'hors-ligne'}" data-id="${esc(x.id)}" data-type="${esc(x.type)}" data-nom="${esc(x.nom)}">
    <div class="ico">${icone(x)}</div>
    <div class="nom">${esc(x.nom)}<button class="renommer" data-act="renommer" title="Renommer cet appareil">✏️</button></div>
    <div class="etat"><i></i>${x.type === 'pc' ? (x.enLigne ? 'Allumé' : 'Éteint ou hors réseau') : (x.enLigne ? 'Appli ouverte' : 'Recevra à l\'ouverture de Passe-Plat')}</div>
    ${n ? `<div class="attente">${n} fichier${n > 1 ? 's' : ''} en attente</div>` : ''}
    <div class="cible">Déposez des fichiers ici</div>
    <div class="boutons">
      <button class="btn petit" data-act="fichiers">Fichiers…</button>
      <button class="btn petit" data-act="dossier">Dossier…</button>
      ${x.type === 'tel' ? '<button class="btn petit discret" data-act="oublier" title="Retirer ce téléphone de la liste">✕</button>' : ''}
    </div>
  </div>`;
}

function brancherCarte(el) {
  const dest = { dest: el.dataset.id, destType: el.dataset.type, destNom: el.dataset.nom };
  el.querySelector('[data-act="fichiers"]').onclick = async () => {
    const chemins = await api('fichiers:choisir', { destNom: dest.destNom });
    if (chemins && chemins.length) envoyer(dest, chemins);
  };
  el.querySelector('[data-act="dossier"]').onclick = async () => {
    const d = await api('dossier:choisir', { titre: 'Dossier à envoyer à ' + dest.destNom });
    if (d) envoyer(dest, [d]);
  };
  el.querySelector('[data-act="renommer"]').onclick = (e) => { e.stopPropagation(); renommer(el, dest); };
  const o = el.querySelector('[data-act="oublier"]');
  if (o) o.onclick = async () => {
    if (!confirm(`Retirer « ${dest.destNom} » de vos appareils ?\nIl réapparaîtra s'il rouvre Passe-Plat.`)) return;
    await api('tel:oublier', { id: dest.dest });
    rafraichir();
  };
  el.addEventListener('dragover', (e) => { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; el.classList.add('survol'); });
  el.addEventListener('dragleave', () => el.classList.remove('survol'));
  el.addEventListener('drop', (e) => {
    e.preventDefault(); e.stopPropagation();
    el.classList.remove('survol');
    finGlisse();
    const f = [...(e.dataTransfer.files || [])];
    if (f.length) envoyer(dest, [], f);
  });
}

// Renommer un appareil (PC ou téléphone) : le nouveau nom s'applique sur tous les appareils de la maison
function renommer(el, dest) {
  const zone = el.querySelector('.nom');
  S.renommage = true;
  zone.innerHTML = `<input class="champ-nom" maxlength="40" value="${esc(dest.destNom)}">
    <span class="aide-nom">Entrée pour valider, Échap pour annuler</span>`;
  const i = zone.querySelector('input');
  i.focus(); i.select();
  let fini = false;
  const fin = async (garder) => {
    if (fini) return; fini = true;
    const nom = i.value.replace(/\s+/g, ' ').trim();
    if (garder && nom && nom !== dest.destNom) {
      try {
        await api('appareil:renommer', { id: dest.dest, type: dest.destType, nom });
        toast(dest.destType === 'tel' ? `Renommé « ${nom} ». Le téléphone prendra ce nom à sa prochaine ouverture de Passe-Plat.` : `Renommé « ${nom} ».`, 'ok', 5000);
      } catch (e) { toast(e.message, 'err', 6000); }
    }
    S.renommage = false;
    await rafraichir();
    majAppareils();
  };
  i.onkeydown = (e) => { if (e.key === 'Enter') fin(true); if (e.key === 'Escape') fin(false); };
  i.onblur = () => fin(true);
  i.onclick = (e) => e.stopPropagation();
}

async function envoyer(dest, chemins, fichiers) {
  try {
    const ids = await api('envoyer', { ...dest, chemins }, fichiers);
    toast(`${ids.length} fichier${ids.length > 1 ? 's' : ''} pour ${dest.destNom}` + (dest.destType === 'tel' ? ' : à récupérer dans Passe-Plat sur le téléphone' : ''), 'ok');
    rafraichir();
  } catch (e) { toast(e.message, 'err', 6000); }
}

// Glisser-déposer : on empêche WebView2 d'ouvrir le fichier, on montre les cibles
let glisseCompte = 0;
function finGlisse() { glisseCompte = 0; document.body.classList.remove('glisse'); $('#depot').hidden = true; }
document.addEventListener('dragenter', (e) => {
  if (![...(e.dataTransfer.types || [])].includes('Files')) return;
  glisseCompte++;
  if (S.vue !== 'appareils') aller('appareils');
  document.body.classList.add('glisse');
  if (!$$('.appareil').length) $('#depot').hidden = false;
});
document.addEventListener('dragleave', () => { if (--glisseCompte <= 0) finGlisse(); });
document.addEventListener('dragover', (e) => e.preventDefault());
document.addEventListener('drop', (e) => { e.preventDefault(); finGlisse(); });

// ---------------------------------------------------------------- transferts en cours
function libelleStatut(e) {
  if (e.statut === 'erreur') return `<span class="rouge">Échec : ${esc(e.erreur)}</span>`;
  if (e.statut === 'livre') return `<span class="vert">Récupéré par le téléphone</span>`;
  const enLigne = S.annuaire && S.annuaire.appareils.some((a) => a.id === e.dest && a.enLigne);
  if (e.destType === 'pc') {
    if (e.fait > 0) return 'Envoi en cours…';
    if (!enLigne) return `En attente : « ${esc(e.destNom)} » est éteint (envoi dès qu'il sera allumé, tant que ce PC reste allumé)`;
    return e.erreur ? `Nouvel essai bientôt (${esc(e.erreur)})` : 'Envoi…';
  }
  if (e.fait > 0) return 'Le téléphone récupère le fichier…';
  return `Prêt : à récupérer dans Passe-Plat sur « ${esc(e.destNom)} »`;
}

function dessinerEnCours(zone) {
  if (!zone) return;
  const boite = S.envois ? S.envois.boite : [];
  const recs = [...S.receptions.values()];
  if (!boite.length && !recs.length) { zone.innerHTML = ''; return; }
  zone.innerHTML = `<h2>Transferts en cours</h2><div class="liste">
    ${recs.map((r) => `<div class="ligne" data-r="${esc(r.id)}"><span class="sens recu">⬇</span>
      <div class="corps"><div class="l1">${esc(r.nom)} <span class="muted">de ${esc(r.de)}</span></div>
      ${r.erreur ? `<div class="l2 rouge">${esc(r.erreur)}</div>` : `<div class="prog"><div style="width:${r.taille ? (100 * r.fait / r.taille).toFixed(1) : 0}%"></div></div>
      <div class="l2">${taille(r.fait)} sur ${taille(r.taille)}</div>`}</div></div>`).join('')}
    ${boite.map((e) => `<div class="ligne" data-e="${esc(e.id)}"><span class="sens">${e.destType === 'pc' ? '💻' : '📱'}</span>
      <div class="corps"><div class="l1">${esc(e.nom)} <span class="muted">→ ${esc(e.destNom)} · ${taille(e.taille)}</span></div>
        ${e.fait > 0 && e.statut === 'attente' ? `<div class="prog"><div style="width:${(100 * e.fait / Math.max(1, e.taille)).toFixed(1)}%"></div></div>` : ''}
        <div class="l2 statut">${libelleStatut(e)}</div></div>
      <div class="outils">${e.statut === 'erreur' ? `<button class="btn petit" data-retry="${esc(e.id)}">Réessayer</button>` : ''}
        <button class="btn petit discret" data-annuler="${esc(e.id)}" title="Annuler">✕</button></div></div>`).join('')}
  </div>`;
  $$('[data-annuler]', zone).forEach((b) => b.onclick = async () => { await api('envoi:annuler', { id: b.dataset.annuler }); rafraichir(); });
  $$('[data-retry]', zone).forEach((b) => b.onclick = async () => { await api('envoi:reessayer', { id: b.dataset.retry }); rafraichir(); });
}

// Progression en direct (sans tout redessiner)
window.addEventListener('pp:progres', (ev) => {
  const p = ev.detail;
  const e = S.envois && S.envois.boite.find((x) => x.id === p.id);
  if (!e) return;
  const neuf = !e.fait;
  e.fait = p.fait; e.taille = p.taille;
  const l = $(`[data-e="${p.id}"]`);
  const bar = l && $('.prog div', l);
  if (bar && !neuf) bar.style.width = (100 * p.fait / Math.max(1, p.taille)).toFixed(1) + '%';
  else dessinerEnCours($('#enCours'));
});

window.addEventListener('pp:reception', (ev) => {
  const r = ev.detail;
  S.receptions.set(r.id, r);
  if (r.erreur) setTimeout(() => { S.receptions.delete(r.id); dessinerEnCours($('#enCours')); }, 8000);
  const l = $(`[data-r="${r.id}"]`);
  const bar = l && $('.prog div', l);
  if (bar && !r.erreur) { bar.style.width = (100 * r.fait / Math.max(1, r.taille)).toFixed(1) + '%'; $('.l2', l).textContent = `${taille(r.fait)} sur ${taille(r.taille)}`; }
  else dessinerEnCours($('#enCours'));
});

window.addEventListener('pp:recu', (ev) => {
  const r = ev.detail;
  S.receptions.delete(r.id);
  if (r.scan) { S.scanAttente = false; S.info.scanActif = false; }
  toast(`Reçu de ${r.de} : ${r.nom}`, 'ok', 5000);
  rafraichir();
  if (S.vue === 'appareils') majAppareils();
});

// ---------------------------------------------------------------- scan
async function demanderScan(oui) {
  S.info.scanActif = await api('scan:demander', { oui });
  S.scanAttente = oui;
  if (S.vue !== 'appareils') aller('appareils'); else majAppareils();
  if (oui && S.annuaire && !S.annuaire.appareils.some((a) => a.type === 'tel'))
    toast("Aucun téléphone n'est encore relié : ajoutez-le d'abord (menu « Ajouter un téléphone »).", 'err', 7000);
}

// ---------------------------------------------------------------- activité
function vueActivite() {
  const h = S.envois ? S.envois.historique : [];
  const focus = document.activeElement && document.activeElement.id;
  $('#main').innerHTML = `
    <div class="entete-vue"><h1>Activité</h1>
      <div><button class="btn" id="dossierRecus">📂 Fichiers reçus</button>
      ${h.length ? '<button class="btn discret" id="effacer">Effacer l\'historique</button>' : ''}</div></div>
    <div id="enCours"></div>
    <h2>Historique</h2>
    ${h.length ? `<div class="liste">${h.map((x) => `<div class="ligne">
      <span class="sens ${x.sens}">${x.sens === 'recu' ? '⬇' : '⬆'}</span>
      <div class="corps"><div class="l1">${esc(x.nom)}${x.scan ? ' <span class="tag">scan</span>' : ''}</div>
        <div class="l2">${x.sens === 'recu' ? 'Reçu de' : 'Envoyé à'} ${esc(x.autre)} · ${taille(x.taille)} · ${quand(x.quand)}</div></div>
      <div class="outils">${x.sens === 'recu' && x.existe ? `<button class="btn petit" data-ouvrir="${esc(x.chemin)}">Ouvrir</button>
        <button class="btn petit" data-montrer="${esc(x.chemin)}">Dans le dossier</button>` : (x.sens === 'recu' ? '<span class="muted small">déplacé ou supprimé</span>' : '')}</div>
    </div>`).join('')}</div>` : '<div class="vide">Rien pour l\'instant.</div>'}`;
  dessinerEnCours($('#enCours'));
  $('#dossierRecus').onclick = () => api('dossier:ouvrir', { path: S.info.dossierReception });
  const ef = $('#effacer'); if (ef) ef.onclick = async () => { if (confirm("Effacer l'historique ? (les fichiers ne sont pas supprimés)")) { await api('historique:effacer'); rafraichir(); } };
  $$('[data-ouvrir]').forEach((b) => b.onclick = () => api('shell:ouvrir', { path: b.dataset.ouvrir }));
  $$('[data-montrer]').forEach((b) => b.onclick = () => api('shell:montrer', { path: b.dataset.montrer }));
  if (focus && $('#' + focus)) $('#' + focus).focus();
}

// ---------------------------------------------------------------- téléphone
const qrSvg = (u) => { const q = qrcode(0, 'M'); q.addData(u); q.make(); return q.createSvgTag({ cellSize: 5, margin: 2, scalable: true }); };

function vueTelephone() {
  const urls = S.info.urls || [];
  const principale = urls[0] || '';
  if (S.reseaux && !S.reseaux.connecteOk) {
    $('#main').innerHTML = `<div class="entete-vue"><h1>Ajouter un téléphone</h1></div>
      <div class="notice err">Ce PC est connecté à un réseau qui n’est pas autorisé : les téléphones ne peuvent pas le joindre.
        Autorisez le réseau de la maison (bandeau ci-dessus, ou Paramètres › Sécurité).</div>`;
    return;
  }
  $('#main').innerHTML = `
    <div class="entete-vue"><h1>Ajouter un téléphone</h1></div>
    <div class="deux">
      <section class="carte">
        <ol class="etapes">
          <li>Connectez le téléphone au <b>Wi-Fi de la maison</b>.</li>
          <li>Visez ce QR code avec l'<b>appareil photo</b> du téléphone, puis touchez le lien.</li>
          <li>Donnez un nom au téléphone (ex. « iPhone de Marion ») et validez.</li>
          <li>Ajoutez l'appli à l'écran d'accueil :
            <ul><li><b>iPhone</b> (Safari) : bouton <b>Partager</b> › <b>« Sur l'écran d'accueil »</b>.</li>
            <li><b>Android</b> (Chrome) : menu <b>⋮</b> › <b>« Ajouter à l'écran d'accueil »</b>.</li></ul></li>
        </ol>
        <p class="aide">Ajoutez de la même façon tous les téléphones de la maison : tous les appareils Passe-Plat du Wi-Fi se voient et peuvent s’envoyer des fichiers.</p>
        ${S.info.code ? `<p class="aide">Le QR code contient le <b>code famille</b> : le téléphone le retient tout seul. Si vous tapez l’adresse à la main, le code « <b>${esc(S.info.code)}</b> » sera demandé.</p>` : ''}
      </section>
      <section class="carte centre">
        <div class="qr" id="qr">${principale ? qrSvg(principale) : ''}</div>
        <select id="adresse">${urls.map((u, i) => `<option value="${i}">${esc(u.replace(/\?.*$/, ''))}${i === 0 && S.info.nomReseau ? ' (recommandé)' : ''}</option>`).join('')}</select>
        <p class="aide">Si le premier QR code ne s'ouvre pas (certains Android), choisissez l'adresse en chiffres.
          Elle peut changer si la box redémarre : il suffira de refaire cette étape.</p>
        <button class="btn" id="copier">Copier l'adresse</button>
      </section>
    </div>`;
  $('#adresse').onchange = () => { $('#qr').innerHTML = qrSvg(urls[+$('#adresse').value]); };
  $('#copier').onclick = async () => { await api('app:copier', { texte: urls[+$('#adresse').value] }); toast('Adresse copiée.', 'ok'); };
}

// ---------------------------------------------------------------- paramètres
function vueParametres() {
  const i = S.info;
  $('#main').innerHTML = `
    <div class="entete-vue"><h1>Paramètres</h1></div>
    <section class="carte">
      <label class="champ"><span>Nom de ce PC</span><input id="nomPc" maxlength="40" value="${esc(i.nomPc)}"></label>
      <p class="aide">Le nom que voient les autres appareils de la maison.</p>
      <label class="champ"><span>Fichiers reçus</span>
        <div class="ligne-champ"><input id="dRec" value="${esc(i.dossierReception)}" readonly><button class="btn" id="chRec">Changer…</button></div></label>
      <label class="champ"><span>Documents scannés (PDF)</span>
        <div class="ligne-champ"><input id="dScan" value="${esc(i.dossierScans)}" readonly><button class="btn" id="chScan">Changer…</button></div></label>
      <label class="case"><input type="checkbox" id="auto" ${i.demarrageAuto ? 'checked' : ''}> Lancer Passe-Plat avec Windows (dans la zone de notification)</label>
      <div class="actions"><button class="btn primaire" id="enreg">Enregistrer</button></div>
    </section>
    <section class="carte">
      <h2>Réseau</h2>
      <p>Adresse pour les téléphones : <b>${esc((i.urls || [])[0] ? i.urls[0].replace(/\?.*$/, '') : '—')}</b></p>
      <p class="aide">Si les autres appareils ne voient pas ce PC, le pare-feu de Windows bloque peut-être Passe-Plat.</p>
      <button class="btn" id="parefeu">Autoriser Passe-Plat dans le pare-feu…</button>
    </section>
    <section class="carte" id="securite">
      <h2>Sécurité</h2>
      <label class="champ"><span>Code famille</span>
        <div class="ligne-champ"><input id="code" maxlength="40" value="${esc(i.code || '')}" placeholder="aucun code" autocomplete="off"><button class="btn" id="enregCode">Enregistrer le code</button></div></label>
      <p class="aide">Avec un code, seuls les appareils qui le connaissent voient ce PC : un invité ou un voisin sur votre Wi-Fi ne peut ni vous envoyer de fichiers ni récupérer les vôtres.
        Mettez <b>le même code sur tous les PC</b> de la maison ; chaque téléphone le demande une fois (il est aussi dans le QR code de « Ajouter un téléphone »).
        Espaces, accents et majuscules ne comptent pas : « Les Martin » = « lesmartin ».</p>
      ${S.reseaux && S.reseaux.autresCode.length ? `<div class="notice err">Ces PC ont Passe-Plat avec un autre code famille (ou sans code) et ne sont donc pas visibles : <b>${S.reseaux.autresCode.map(esc).join(', ')}</b>. Mettez le même code partout.</div>` : ''}
      <h3>Réseaux</h3>
      <p class="aide">Passe-Plat ne répond que sur les réseaux autorisés. Ailleurs (hôtel, gare, école, lieu public), ce PC est invisible : personne ne peut lui envoyer de fichiers ni le joindre.</p>
      <div class="liste reseaux">${(S.reseaux ? S.reseaux.reseaux : []).map(ligneReseau).join('') || '<p class="aide">Aucun réseau détecté.</p>'}</div>
    </section>
    <section class="carte">
      <h2>Espace disque</h2>
      <p class="aide">Passe-Plat garde parfois des fichiers sur ce PC : copies de fichiers envoyés d’un téléphone à un autre appareil
        (effacées un jour après leur récupération, ou au bout de 7 jours), réceptions interrompues, mises à jour téléchargées.
        Vos fichiers, reçus ou envoyés, ne sont jamais concernés.</p>
      <div id="cache"><button class="btn" id="cacheVoir">Effacer le cache…</button></div>
    </section>
    <section class="carte">
      <h2>Version ${esc(i.version)}</h2>
      <div id="maj"><button class="btn" id="verifier">Rechercher une mise à jour</button> <button class="btn" id="raccourcis">Créer les raccourcis (Bureau, menu Démarrer)</button></div>
      <p class="aide">Fermer la fenêtre laisse Passe-Plat actif pour recevoir les fichiers.
        <a href="#" id="quitter">Quitter complètement</a></p>
    </section>`;
  let dRec = i.dossierReceptionSaisi, dScan = i.dossierScansSaisi;
  $('#chRec').onclick = async () => { const d = await api('dossier:choisir', { titre: 'Dossier des fichiers reçus', defaut: i.dossierReception }); if (d) { dRec = d; $('#dRec').value = d; } };
  $('#chScan').onclick = async () => { const d = await api('dossier:choisir', { titre: 'Dossier des documents scannés', defaut: i.dossierScans }); if (d) { dScan = d; $('#dScan').value = d; } };
  $('#enreg').onclick = async () => {
    try {
      S.info = await api('config:save', { nomPc: $('#nomPc').value, dossierReception: dRec || '', dossierScans: dScan || '', demarrageAuto: $('#auto').checked });
      toast('Enregistré.', 'ok');
      S.annuaire = null;
      dessiner();
      rafraichir();
    } catch (e) { toast(e.message, 'err'); }
  };
  $('#parefeu').onclick = async () => {
    const r = await api('parefeu');
    toast(r === true ? 'Pare-feu réglé.' : r === 'annule' ? 'Annulé.' : 'Échec : ' + r, r === true ? 'ok' : 'err');
  };
  $('#verifier').onclick = () => verifierMaj(true);
  $('#enregCode').onclick = async () => {
    const code = $('#code').value;
    if (S.info.code && !code.trim() && !confirm('Supprimer le code famille ? Tout appareil du réseau pourra de nouveau voir ce PC.')) return;
    try {
      S.info = await api('code:save', { code });
      toast(S.info.code ? 'Code famille enregistré : « ' + S.info.code + ' ». Mettez le même sur les autres PC.' : 'Code famille supprimé.', 'ok', 6000);
      S.annuaire = null;
      await chargerReseaux();
      dessiner();
      rafraichir();
    } catch (e) { toast(e.message, 'err'); }
  };
  $$('[data-r-ok]').forEach((b) => b.onclick = () => choisirReseau(b.dataset.rOk, true));
  $$('[data-r-non]').forEach((b) => b.onclick = () => choisirReseau(b.dataset.rNon, false));
  $$('[data-r-oubli]').forEach((b) => b.onclick = async () => { try { S.reseaux = await api('reseau:oublier', { cle: b.dataset.rOubli }); dessiner(); } catch (e) { toast(e.message, 'err'); } });
  $('#cacheVoir').onclick = inventaireCache;
  $('#raccourcis').onclick = async () => { try { await api('app:raccourcis'); toast('Raccourcis créés.', 'ok'); } catch (e) { toast(e.message, 'err'); } };
  $('#quitter').onclick = (e) => { e.preventDefault(); if (confirm("Quitter Passe-Plat ? Ce PC ne recevra plus de fichiers jusqu'à sa réouverture.")) api('app:quitter'); };
}

function ligneReseau(x) {
  const etat = x.etat === 'ok' ? '✅ Autorisé' : x.etat === 'non' ? '⛔ Invisible' : '❔ En attente de votre choix (invisible)';
  const bouton = x.etat !== 'ok' ? `<button class="btn petit" data-r-ok="${esc(x.cle)}">Autoriser</button>` : `<button class="btn petit" data-r-non="${esc(x.cle)}">Rendre invisible</button>`;
  const oubli = x.connecte ? '' : ` <button class="btn petit discret" data-r-oubli="${esc(x.cle)}" title="Oublier ce réseau">✕</button>`;
  return `<div class="ligne-reseau"><div><b>${esc(x.nom)}</b>${x.connecte ? ' <span class="tag">connecté</span>' : ''}<div class="aide" style="margin:2px 0 0">${etat}</div></div><span>${bouton}${oubli}</span></div>`;
}

// ---------------------------------------------------------------- cache
const CACHE_TYPES = { transit: 'Copie en transit', orphelin: 'Copie oubliée', partiel: 'Réception interrompue', maj: 'Mise à jour' };

async function inventaireCache() {
  const z = $('#cache');
  if (!z) return;
  z.innerHTML = '<p class="aide">Recherche des fichiers…</p>';
  let inv;
  try { inv = await api('cache:inventaire'); } catch (e) { z.innerHTML = '<button class="btn" id="cacheVoir">Effacer le cache…</button>'; $('#cacheVoir').onclick = inventaireCache; return toast(e.message, 'err'); }
  const l = inv.elements || [];
  if (!l.length) {
    z.innerHTML = '<p><b>Rien à effacer</b> : aucun fichier gardé par Passe-Plat sur ce PC.</p><button class="btn" id="cacheVoir">Vérifier à nouveau</button>';
    $('#cacheVoir').onclick = inventaireCache;
    return;
  }
  const attente = l.filter((x) => x.type === 'transit' && /pas encore/.test(x.detail)).length;
  z.innerHTML = `<p><b>${l.length} fichier${l.length > 1 ? 's' : ''} seront effacés de ce PC (${taille(inv.total)} libérés) :</b></p>
    <div class="liste cache">${l.map((x) => `<div class="ligne-cache"><div><b>${esc(x.nom)}</b><div class="aide" style="margin:2px 0 0">${esc(CACHE_TYPES[x.type] || x.type)} · ${esc(x.detail)}</div></div><span>${taille(x.taille)}</span></div>`).join('')}</div>
    ${attente ? `<div class="notice err" style="margin-top:12px">${attente > 1 ? attente + ' fichiers n’ont' : 'Un fichier n’a'} pas encore été récupéré${attente > 1 ? 's par leur' : ' par son'} destinataire : il${attente > 1 ? 's' : ''} ne pourr${attente > 1 ? 'ont' : 'a'} plus l’être.</div>` : ''}
    ${inv.transfertsEnCours ? '<p class="aide">Un transfert est en cours : les fichiers qu’il utilise ne sont pas dans la liste.</p>' : ''}
    <div class="actions"><button class="btn danger" id="cacheOk">Effacer (${taille(inv.total)})</button> <button class="btn" id="cacheNon">Annuler</button></div>`;
  $('#cacheNon').onclick = () => { z.innerHTML = '<button class="btn" id="cacheVoir">Effacer le cache…</button>'; $('#cacheVoir').onclick = inventaireCache; };
  $('#cacheOk').onclick = async () => {
    $('#cacheOk').disabled = true;
    try {
      const r = await api('cache:vider', { chemins: l.map((x) => x.chemin) });
      const ech = r.echecs || [];
      toast(`${r.supprimes} fichier${r.supprimes > 1 ? 's' : ''} effacé${r.supprimes > 1 ? 's' : ''} : ${taille(r.libere)} libérés.` + (ech.length ? ` ${ech.length} n’ont pas pu l’être (en cours d’utilisation).` : ''), ech.length ? 'err' : 'ok', 6000);
      z.innerHTML = '<button class="btn" id="cacheVoir">Effacer le cache…</button>'; $('#cacheVoir').onclick = inventaireCache;
      rafraichir();
    } catch (e) { toast(e.message, 'err'); $('#cacheOk').disabled = false; }
  };
}

// ---------------------------------------------------------------- mises à jour
async function verifierMaj(manuel) {
  try {
    const u = await api('update:check');
    if (!u.available) { if (manuel) toast('Passe-Plat est à jour (' + u.current + ').', 'ok'); return; }
    const zone = manuel && $('#maj') ? $('#maj') : null;
    const html = `<div class="notice maj"><b>Nouvelle version ${esc(u.latest)}</b>${u.notes ? `<div class="notes">${esc(u.notes)}</div>` : ''}
      ${u.zipUrl && u.installed ? '<button class="btn primaire petit" id="installer">Installer maintenant</button>' : `<button class="btn petit" id="page">Télécharger</button>`}</div>`;
    if (zone) zone.innerHTML = html; else $('#majBar').innerHTML = html;
    const b = $('#installer');
    if (b) b.onclick = async () => { b.disabled = true; b.textContent = 'Installation…'; try { await api('update:install', u); } catch (e) { toast(e.message, 'err'); b.disabled = false; b.textContent = 'Installer maintenant'; } };
    const p = $('#page'); if (p) p.onclick = () => api('app:url', { url: u.pageUrl });
  } catch (e) { if (manuel) toast('Vérification impossible : ' + e.message, 'err'); }
}

// ---------------------------------------------------------------- démarrage
(async function () {
  try { await chargerInfo(); } catch (e) { $('#main').innerHTML = `<div class="notice err">${esc(e.message)}</div>`; return; }
  await chargerReseaux();
  dessiner();
  rafraichir();
  setTimeout(() => verifierMaj(false), 4000);
})();
