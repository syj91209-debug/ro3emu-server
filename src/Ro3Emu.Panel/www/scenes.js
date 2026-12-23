// The scenes behind the public pages: a picture of the game's world across the top of the page (scenes/*.svg, drawn for
// this site), a few of its monsters, and the colours of everything below it (scenes.css). The homepage shows the kind of
// map most players are on (pages/home.js); every other page has its own scene, and a single map or monster the scene of
// its map. The admin pages have none. docs/guide/panel.md.
'use strict';

const stage = document.getElementById('stage');

/** The kinds of map the server names (PanelMapKinds), and so of scene. */
const sceneKinds = ['town', 'meadow', 'forest', 'sand', 'sea', 'mine', 'magic', 'war'];
const sceneKind = kind => sceneKinds.includes(kind) ? kind : 'meadow';

/** A town is bright from 06:00 to 18:00 on the visitor's clock and lit by its lamps the rest of the day. */
const townByDay = () => { const hour = new Date().getHours(); return hour >= 6 && hour < 18; };

const monsterPicture = name => `/img/monsters/headicon_monster_${name}.png`;
const npcPicture = name => `/img/npcs/${name}.png`;
const kafraPicture = npcPicture('temphead_npc_100045');
const catPicture = npcPicture('temphead_npc_100135');
const cookPicture = npcPicture('temphead_npc_3catdown1');

/** What stands in front of (or around) a monster of each look; the others are only styled (scenes.css). */
const mobFronts = { bush: 'bush', fern: 'fern', cart: 'cart', mound: 'mound', stall: 'stall-1' };

/**
 * One monster of a scene: its picture, its look, where it stands (left in %, bottom and width in px) and how late its
 * movement starts. On a phone it stands at `phone` ([left, bottom, width]) or stays away. A picture the server does not
 * have (it was started without its icons) takes the monster with it.
 */
function mob([picture, look, left, bottom, width, delay = 0, phone]) {
  const node = h('span', { class: `mob ${look}${phone ? '' : ' wide-only'}`, 'aria-hidden': 'true' },
    h('img', { src: picture.startsWith('/') ? picture : monsterPicture(picture), alt: '', onerror: () => node.remove() }),
    mobFronts[look] && h('i', { class: 'front' }));
  const at = { x: left + '%', b: bottom + 'px', w: width + 'px', d: `-${delay}s` };
  if (phone) Object.assign(at, { px: phone[0] + '%', pb: phone[1] + 'px', pw: phone[2] + 'px' });
  for (const [name, value] of Object.entries(at)) node.style.setProperty('--' + name, value);
  if (look === 'stall') node.querySelector('.front').classList.add('s' + (Math.round(delay) % 3 + 1));
  return node;
}

/** The header strips: the colours of the page (kind), the picture and the monsters on it. */
const strips = {
  library: { kind: 'magic', art: 'library', cast: [['whisper', 'ghost', 62, 150, 84], ['deviruchi', 'portal', 88, 60, 96, 2, [80, 74, 60]]] },
  forest: { kind: 'forest', art: 'forest', cast: [['spore', 'fern', 58, 6, 150, 0], ['coco', 'fern', 72, 0, 150, 2, [62, 40, 100]], ['snake', 'fern', 86, 8, 150, 1]] },
  fields: { kind: 'meadow', art: 'fields', cast: [['poring', 'free', 62, 48, 84, 0, [66, 44, 52]], ['drops', 'free', 74, 64, 62, .6], ['poporing', 'free', 87, 44, 76, 1, [83, 50, 46]]] },
  dunes: { kind: 'sand', art: 'dunes', cast: [['mummy', 'mound', 56, 34, 150], ['minorous', 'mound', 70, 34, 158, 2, [66, 38, 104]], ['matyr', 'mound', 85, 32, 146, 1]] },
  mine: { kind: 'mine', art: 'mine', cast: [['skelworker', 'cart', 58, 56, 128, 0, [68, 46, 88]], ['martin', 'cart', 71, 56, 128, .4], ['cramp', 'cart', 85, 56, 116, .9]] },
  sea: { kind: 'sea', art: 'sea', cast: [['marinesphere', 'swim', 58, 110, 88], ['marc', 'bub', 71, 70, 100, 1, [72, 60, 70]], ['swordfish', 'bub', 85, 90, 104, 2]] },
  sandbox: { kind: 'war', art: 'sandbox', cast: [['orkwarrior', 'token', 60, 74, 92], ['koboldleader', 'token', 74, 84, 92, 2, [76, 60, 62]], ['orcbaby', 'token', 86, 64, 84, 3]] },
  market: { kind: 'town', art: 'market', cast: [[catPicture, 'stall', 58, 40, 136, 1], [kafraPicture, 'stall', 71, 40, 136, 0, [68, 36, 96]], [cookPicture, 'stall', 84, 40, 136, 2]] },
  meadowList: { kind: 'meadow', art: 'fields', cast: [['poring', 'free', 64, 46, 84, 0, [66, 44, 52]], ['angeling', 'free', 76, 130, 74, .5], ['marin', 'free', 88, 46, 72, 1, [83, 50, 46]]] },
  podium: { kind: 'meadow', art: 'meadow', tall: true, cast: [['drops', 'free', 50, 56, 66, 0], ['poporing', 'free', 93, 56, 70, 1]] },
  gate: { kind: 'meadow', art: 'meadow', tall: true, cast: [['poring', 'free', 14, 60, 110, 0, [4, 40, 62]], ['drops', 'free', 26, 44, 80, .5], ['marin', 'free', 70, 46, 84, 1], ['poporing', 'free', 83, 68, 100, .3, [80, 44, 58]]] },
};

/** The strip of a page about one map, by the map's kind. */
const kindStrips = { town: 'market', meadow: 'fields', forest: 'forest', sand: 'dunes', sea: 'sea', mine: 'mine', magic: 'library', war: 'sandbox' };

/** Which strip a page has, by its path. A map's or a monster's own page sets its strip once it knows the map (mapScene). */
const pageStrips = [
  [/^\/(items|cards|crafting|classes|skills|elements|database)\b/, 'library'],
  [/^\/(monsters|pets|mounts)\b/, 'forest'],
  [/^\/maps\b/, 'fields'],
  [/^\/(events|mvps)\b/, 'dunes'],
  [/^\/(online|news|profiles)\b/, 'meadowList'],
  [/^\/rankings\b/, 'podium'],
  [/^\/(guilds|territory)\b/, 'sandbox'],
  [/^\/(login|register)\b/, 'gate'],
  [/^\/(market|shops?|account|characters)\b/, 'market'],
];

let sceneNow = '';

/** Colours the document (or none: the admin pages keep the plain look). */
function paintDocument(kind, day) {
  const root = document.documentElement;
  root.classList.remove('themed', 'by-day', ...sceneKinds.map(k => 't-' + k));
  if (kind) root.classList.add('themed', 't-' + kind, ...(day ? ['by-day'] : []));
}

/** Puts a picture and its monsters behind the top of the page. Nothing changes when it is already there. */
function showScene(key, { kind, art, cast = [], tall, home }) {
  const day = kind === 'town' && townByDay();
  const picture = kind === 'town' ? art + (day ? '-day' : '-night') : art;
  const id = key + ':' + picture;
  if (id === sceneNow) return;
  sceneNow = id;
  paintDocument(kind, day);
  document.documentElement.classList.toggle('scene-tall', !!tall);
  document.documentElement.classList.toggle('scene-home', !!home);
  const painting = h('div', { class: 'painting' });
  painting.style.setProperty('--art', `url(/scenes/${picture}.svg)`);
  stage.replaceChildren(painting, ...cast.map(mob));
}

function clearScene() {
  sceneNow = '';
  paintDocument(null);
  document.documentElement.classList.remove('scene-tall', 'scene-home');
  stage.replaceChildren();
}

const showStrip = name => showScene(name, strips[name]);

/** The scene of the page at a path, before the page has loaded (app.js route). */
function pageScene(path, section) {
  if (section === 'admin') { clearScene(); return; }
  if (path === '/') { homeScene(lastKind()); return; }
  // the pages of one map or monster keep the scene on screen until they know their own
  if (/^\/(maps|monsters)\/\d+$/.test(path) && sceneNow && !sceneNow.startsWith('home')) return;
  const strip = pageStrips.find(([pattern]) => pattern.test(path));
  showStrip(strip ? strip[1] : 'fields');
}

/** The scene of a page about one map (a monster's page: the map it lives on). */
const mapScene = kind => { if (/^\/(maps|monsters)\/\d+$/.test(location.pathname)) showStrip(kindStrips[sceneKind(kind)]); };

// ---------------------------------------------------------------- the homepage's scene

const homeArt = { town: 'town' };
const homeScene = kind => showScene('home-' + kind, { kind, art: homeArt[kind] || kind, home: true });
function lastKind() { try { return sceneKind(localStorage.getItem('scene')); } catch { return 'meadow'; } }
function rememberKind(kind) { try { localStorage.setItem('scene', kind); } catch { /* private window: nothing to remember */ } }

// ---------------------------------------------------------------- the tabs under the strip

const sectionTabs = [
  { label: 'Database', at: /^\/(database|items|cards|crafting|classes|skills|elements|monsters|pets|mounts|maps|events|mvps|shops)\b/, tabs: [
    ['Items', '/items'], ['Monsters', '/monsters'], ['Maps', '/maps'], ['Cards', '/cards'], ['Crafting', '/crafting'],
    ['Classes & skills', '/classes', /^\/(classes|skills)\b/], ['Pets', '/pets'], ['Mounts', '/mounts'], ['Shops', '/shops'],
    ['Elements & EXP', '/elements'], ['Event calendar', '/events'], ['MVP timers', '/mvps']] },
  { label: 'Community', at: /^\/(online|rankings|guilds|territory|news|profiles)\b/, tabs: [
    ["Who's online", '/online'], ['Rankings', '/rankings'], ['Guilds', '/guilds'], ['Territory', '/territory'], ['News', '/news']] },
  { label: 'Kafra Shop', at: /^\/shop(\/|$)/, tabs: [['Sacred Crystals', '/shop', /^\/shop$/], ['Special packs', '/shop/packs'], ['Kafra Journey', '/shop/journey']] },
];

function tabsOf(path) {
  const group = sectionTabs.find(g => g.at.test(path));
  if (!group) return null;
  return h('nav', { class: 'tabs', 'aria-label': group.label }, group.tabs.map(([label, href, at]) =>
    link(href, { 'aria-current': (at ? at.test(path) : path === href || path.startsWith(href + '/')) ? 'page' : null }, label)));
}

/**
 * After a page is drawn (app.js render): its heading stands on the strip, so the section's tabs and the heading's
 * buttons move into a row under it, and the strip grows with a heading taller than it.
 */
function dressView() {
  const head = view.querySelector(':scope > .page-head');
  view.classList.toggle('bleed', !!view.querySelector(':scope > .home'));
  if (!sceneNow || !head) { stage.style.removeProperty('height'); return; }
  const actions = head.querySelector(':scope > .actions');
  const tabs = tabsOf(location.pathname.replace(/\/+$/, '') || '/');
  if (actions || tabs) head.after(h('div', { class: 'tab-row' }, tabs, actions));
  const current = tabs?.querySelector('[aria-current]');
  if (current) tabs.scrollLeft = current.offsetLeft - 24;
  fitStrip(head);
}

const stripWatch = new ResizeObserver(() => { const head = view.querySelector(':scope > .page-head'); if (sceneNow && head) fitStrip(head); });
function fitStrip(head) {
  stripWatch.disconnect();
  stripWatch.observe(head);
  const below = parseFloat(getComputedStyle(head).getPropertyValue('--below')) || 64;
  stage.style.height = Math.round(head.getBoundingClientRect().bottom + scrollY + below) + 'px';
}

addEventListener('scroll', () => topBar.classList.toggle('scrolled', scrollY > 16), { passive: true });

// ---------------------------------------------------------------- players' heads

/** A character's head, the picture the player wears in the game; a letter when there is none. */
function face(src, name) {
  const letter = () => h('span', { class: 'av letter', 'aria-hidden': 'true' }, [...String(name || '?')][0]);
  if (!src) return letter();
  const node = h('img', { class: 'av', src, alt: '', loading: 'lazy', onerror: () => node.replaceWith(letter()) });
  return node;
}

/** A player's head and name, a link to the public profile. */
const playerName = p => link('/profiles/' + encodeURIComponent(p.name), { class: 'named row-link player', translate: 'no' }, face(p.avatar, p.name), h('span', null, p.name));

/** The online players by the map they are on, the busiest first: [{ kind, mapId, map, image, players }]. */
function playersByMap(players) {
  const maps = new Map();
  for (const p of players) {
    const key = p.mapId || p.map;
    if (!maps.has(key)) maps.set(key, { kind: sceneKind(p.mapKind), mapId: p.mapId, map: p.map, image: p.mapImage, players: [] });
    maps.get(key).players.push(p);
  }
  return [...maps.values()].sort((a, b) => b.players.length - a.players.length);
}

/** A map's shape in the scene's colour. */
function mapShape(src) {
  const node = h('div', { class: 'shape' + (src ? '' : ' none'), 'aria-hidden': 'true' });
  if (src) node.style.setProperty('--m', `url("${src}")`);
  return node;
}

/** The colours of one panel (a map's card, a group of players) by its map's kind, whatever the page's own are. */
const kindClass = kind => { const k = sceneKind(kind); return `themed t-${k}${k === 'town' ? ' by-day' : ''}`; };
