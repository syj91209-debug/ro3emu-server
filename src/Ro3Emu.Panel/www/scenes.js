// The scenes behind the public pages: a painting of the game's world across the top of the page, a few of its monsters, and the colours of everything below it (scenes.css). The homepage shows the kind of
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

/**
 * The moving picture of a monster or an NPC, by its icon's address: rendered from the game's own model
 * (docs/guide/panel.md, Pictures of the scenes), with its first frame for visitors who asked for less motion. The icon
 * itself when the server has no such picture, and `gone` when it has no icon either.
 */
function moving(icon, { walking, gone } = {}) {
  const picture = `/img/motion/${icon.split('/').pop().split('.')[0]}${walking ? '_walking' : ''}`;
  const flat = () => node.replaceWith(h('img', { class: 'flat', src: icon, alt: '', onerror: e => { e.target.remove(); gone?.(); } }));
  const node = h('picture', null, h('source', { media: '(prefers-reduced-motion:reduce)', srcset: picture + '_still.webp' }),
    h('img', { src: picture + '.webp', alt: '', onerror: flat }));
  return node;
}

/**
 * One monster of a scene: its picture, its look (stand, walk up and down, fly, swim: scenes.css), where it stands (left
 * in %, bottom and width in px) and how late its movement starts. On a phone it stands at `phone` ([left, bottom,
 * width]) or stays away. Those on the right half look back into the scene.
 */
function mob([icon, look, left, bottom, width, delay = 0, phone]) {
  const src = icon.startsWith('/') ? icon : monsterPicture(icon);
  const node = h('span', { class: `mob ${look}${left > 56 && look !== 'walk' ? ' back' : ''}${phone ? '' : ' wide-only'}`, 'aria-hidden': 'true' },
    look !== 'swim' && h('i'), moving(src, { walking: look === 'walk', gone: () => node.remove() }));
  const at = { x: left + '%', b: bottom + 'px', w: width + 'px', d: `-${delay}s` };
  if (phone) Object.assign(at, { px: phone[0] + '%', pb: phone[1] + 'px', pw: phone[2] + 'px' });
  for (const [name, value] of Object.entries(at)) node.style.setProperty('--' + name, value);
  return node;
}

/** What drifts through a scene's air (petals, fireflies, bubbles, embers): the places and paces; the look is scenes.css's. */
function drift(count) {
  return h('div', { class: 'drift', 'aria-hidden': 'true' }, Array.from({ length: count }, (_, i) => {
    const node = h('i');
    const of = (step, from, to) => from + i * step % 101 / 100 * (to - from);
    for (const [name, value] of Object.entries({ l: of(37, 0, 100) + '%', h: of(61, 8, 88) + '%', s: of(43, 0.6, 1.5), t: of(29, 11, 24) + 's', e: `-${of(71, 0, 24)}s`, o: of(53, 0.45, 1) }))
      node.style.setProperty('--' + name, value);
    return node;
  }));
}

/** The header strips: the colours of the page (kind), the painting and the monsters on it. */
const strips = {
  library: { kind: 'magic', art: 'library', cast: [['whisper', 'fly', 62, 96, 74], ['marionette', 'stand', 74, 66, 78, 1], ['deviruchi', 'stand', 87, 62, 92, 2, [80, 42, 58]]] },
  forest: { kind: 'forest', art: 'forest', cast: [['spore', 'walk', 56, 62, 86, 0], ['coco', 'stand', 74, 74, 112, 2, [70, 40, 76]], ['wormtail', 'stand', 88, 64, 84, 1]] },
  fields: { kind: 'meadow', art: 'fields', cast: [['poring', 'walk', 58, 62, 84, 0, [64, 40, 52]], ['drops', 'stand', 78, 92, 58, 0.6], ['poporing', 'stand', 88, 60, 84, 1]] },
  dunes: { kind: 'sand', art: 'sand', cast: [['mummy', 'walk', 56, 74, 70], ['minorous', 'stand', 72, 60, 150, 2, [64, 38, 96]], ['matyr', 'stand', 88, 74, 104, 1]] },
  mine: { kind: 'mine', art: 'mine', cast: [['skelworker', 'walk', 56, 70, 68, 0], ['martin', 'stand', 73, 62, 104, 0.4, [68, 40, 74]], ['cramp', 'stand', 87, 66, 96, 0.9]] },
  sea: { kind: 'sea', art: 'sea', cast: [['marina', 'swim', 58, 120, 66], ['marc', 'swim', 71, 78, 96, 1, [72, 60, 64]], ['swordfish', 'swim', 85, 104, 112, 2]] },
  castle: { kind: 'war', art: 'war', cast: [['orkwarrior', 'stand', 62, 62, 104, 0], ['koboldleader', 'stand', 76, 60, 98, 2, [74, 40, 66]], ['orcbaby', 'stand', 88, 60, 90, 3]] },
  market: { kind: 'town', art: 'market', cast: [[catPicture, 'stand', 61, 60, 78, 1], [kafraPicture, 'stand', 73, 58, 64, 0, [78, 38, 46]], [cookPicture, 'stand', 85, 60, 84, 2]] },
  cottage: { kind: 'meadow', art: 'cottage', cast: [['poring', 'walk', 58, 62, 84, 0, [64, 40, 52]], ['angeling', 'fly', 77, 120, 84, 0.5], ['marin', 'stand', 88, 62, 78, 1]] },
  podium: { kind: 'meadow', art: 'arena', tall: true, cast: [['drops', 'stand', 48, 62, 66, 0], ['poporing', 'stand', 93, 64, 74, 1]] },
  gate: { kind: 'meadow', art: 'gate', tall: true, cast: [['poring', 'walk', 9, 66, 104, 0, [4, 40, 62]], ['lunatic', 'stand', 26, 60, 84, 0.5], ['marin', 'stand', 70, 60, 84, 1], ['poporing', 'stand', 84, 74, 104, 0.3, [78, 44, 58]]] },
};

/** The strip of a page about one map, by the map's kind. */
const kindStrips = { town: 'market', meadow: 'fields', forest: 'forest', sand: 'dunes', sea: 'sea', mine: 'mine', magic: 'library', war: 'castle' };

/** Which strip a page has, by its path. A map's or a monster's own page sets its strip once it knows the map (mapScene). */
const pageStrips = [
  [/^\/(items|cards|crafting|classes|skills|elements|database)\b/, 'library'],
  [/^\/(monsters|pets|mounts)\b/, 'forest'],
  [/^\/maps\b/, 'fields'],
  [/^\/(events|mvps)\b/, 'dunes'],
  [/^\/(online|news|profiles)\b/, 'cottage'],
  [/^\/rankings\b/, 'podium'],
  [/^\/(guilds|territory)\b/, 'castle'],
  [/^\/(login|register)\b/, 'gate'],
  [/^\/(market|shops?|account|characters)\b/, 'market'],
];

let sceneNow = '';

/** Colours the document (or none: the admin pages keep the plain look). */
function paintDocument(kind, day) {
  const root = document.documentElement;
  root.classList.remove(...[...root.classList].filter(c => /^(themed|by-day|[tp]-.+)$/.test(c)));
  if (kind) root.classList.add('themed', 't-' + kind, ...(day ? ['by-day'] : []));
}

/**
 * The painting of a scene, one of the game's own (docs/guide/panel.md), and the words' colours that suit it
 * (scenes.css .p-*). A server without it shows the drawing of the kind of map (scenes/*.svg) in that kind's colours.
 */
function painting(art, drawing) {
  const root = document.documentElement;
  const node = h('div', { class: 'painting' });
  const drawn = () => {
    root.classList.remove('p-' + art);
    node.replaceChildren();
    node.classList.add('drawn');
    node.style.setProperty('--art', `url(/scenes/${drawing}.svg)`);
  };
  root.classList.add('p-' + art);
  node.append(h('picture', null, h('source', { media: '(max-width:600px)', srcset: `/img/scenes/${art}-s.webp` }),
    h('img', { src: `/img/scenes/${art}.webp`, alt: '', onload: e => e.target.classList.add('here'), onerror: drawn })));
  return node;
}

/** Puts a painting and its monsters behind the top of the page. Nothing changes when it is already there. */
function showScene(key, { kind, art, cast = [], tall, home }) {
  const day = kind === 'town' && townByDay();
  const hour = day ? '-day' : '-night';
  const id = key + ':' + art + hour;
  if (id === sceneNow) return;
  sceneNow = id;
  paintDocument(kind, day);
  document.documentElement.classList.toggle('scene-tall', !!tall);
  document.documentElement.classList.toggle('scene-home', !!home);
  stage.replaceChildren(painting(art === 'town' ? art + hour : art, kind === 'town' ? kind + hour : kind), drift(home ? 22 : 11), ...cast.map(mob));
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

const homeScene = kind => showScene('home-' + kind, { kind, art: kind, home: true });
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

/** The same head in the frame of the scene it is shown in: a wreath, a crown, pearls, runes (scenes/frame-*.svg). */
const medal = (src, name, kind) => h('span', { class: 'medal' + (kind ? ' ' + kind : '') }, face(src, name));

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

/** A map's shape, lit, over the painting of its kind (.land). */
function mapShape(src) {
  const node = h('div', { class: 'shape' + (src ? '' : ' none'), 'aria-hidden': 'true' });
  if (src) node.style.setProperty('--m', `url("${src}")`);
  return h('div', { class: 'land' }, h('div', { class: 'lift' }, node));
}

/** The colours of one panel (a map's card, a group of players) by its map's kind, whatever the page's own are. */
const kindClass = kind => { const k = sceneKind(kind); return `themed t-${k}${k === 'town' ? ' by-day' : ''}`; };
