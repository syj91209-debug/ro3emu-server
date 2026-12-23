// The homepage: the kind of map most players are on right now, with those players in it, then what there is to do today,
// the news, the level board and the field bosses. Built on app.js, scenes.js and pages/database.js.
'use strict';

routes.push([/^\/$/, homePage, 'home']);

/** The most players a scene shows; the board names how many more there are. */
const homeCrowd = 4;

/** Where the players stand, by how many there are: left in %. */
const homePlaces = { 1: [52], 2: [45, 60], 3: [41, 53, 65], 4: [40.5, 49.3, 58.1, 66.9] };
const homePhonePlaces = { 1: [50], 2: [30, 70], 3: [19, 50, 81], 4: [14, 38, 62, 86] };

/** How high each player stands: from the ground in a town, on the grass or in the sand, else from the top. */
const homeHeights = {
  town: { from: 'bottom', at: [66, 66, 66, 66] },
  meadow: { from: 'bottom', at: [176, 190, 150, 182] },
  sand: { from: 'bottom', at: [86, 98, 78, 92] },
  mine: { from: 'rope', at: [236, 270, 210, 256] },
  forest: { from: 'hole', at: [262, 190, 290, 226] },
  sea: { from: 'top', at: [210, 296, 230, 300] },
  magic: { from: 'top', at: [300, 196, 320, 230] },
  war: { from: 'top', at: [172, 330, 110, 290] },
};

const homeCasts = {
  town: [[kafraPicture, 'stall', 7, 40, 164, 0, [2, 24, 104]], [catPicture, 'stall', 21, 40, 164, 1, [66, 24, 104]], [cookPicture, 'stall', 87, 34, 164, 2],
    ['poring', 'free', 34.6, 30, 62, .5, [44, 20, 46]], ['drops', 'free', 78.5, 20, 58, 1]],
  meadow: [['poring', 'free', 33, 58, 116, 0, [6, 34, 72]], ['drops', 'free', 44.5, 28, 82, .5, [42, 22, 52]], ['poring', 'free', 62, 54, 96, 1],
    ['poporing', 'free', 8, 40, 96, .8, [74, 40, 66]], ['marin', 'free', 21, 24, 78, .2], ['drops', 'free', 93, 30, 92, 1.2], ['poporing', 'free', 53, 70, 66, .9]],
  mine: [['skelworker', 'cart', 37, 30, 168, 0, [4, 26, 106]], ['martin', 'cart', 52, 30, 168, .4, [64, 26, 106]], ['giearth', 'cart', 67, 30, 150, .7], ['tarou', 'cart', 9, 30, 140, .2], ['cramp', 'cart', 86, 30, 140, .9]],
  sand: [['mummy', 'mound', 42.5, 26, 210, 0, [2, 18, 130]], ['minorous', 'mound', 56, 18, 220, 2, [58, 14, 136]], ['matyr', 'mound', 5, 20, 200, 1], ['mutantverit', 'mound', 22, 34, 180, 3.4], ['drainliar', 'mound', 83, 24, 190, 4]],
  sea: [['marinesphere', 'swim', 35, 110, 104, 0, [6, 60, 68]], ['phen', 'swim', 47, 78, 128, 3, [40, 30, 80]], ['marc', 'bub', 63, 70, 124, 1, [74, 56, 76]], ['swordfish', 'bub', 7, 60, 130, 2], ['hydra', 'bub', 22, 96, 104, 4], ['marina', 'swim', 87, 90, 112, 5]],
  forest: [['spore', 'fern', 40, 16, 200, 0, [0, 10, 130]], ['coco', 'fern', 51.5, 10, 190, 2, [60, 6, 130]], ['snake', 'fern', 6, 22, 190, 1], ['horn', 'fern', 21, 10, 190, 3], ['wormtail', 'fern', 74, 16, 190, 4], ['spore', 'fern', 89, 24, 160, 2.5]],
  magic: [['whisper', 'ghost', 34, 96, 104, 0, [40, 60, 64]], ['whisper', 'ghost', 69, 70, 88, 3], ['deviruchi', 'portal', 6, 54, 128, 1, [6, 26, 80]], ['windghost', 'portal', 20, 90, 116, 3], ['marionette', 'portal', 50, 48, 120, 2, [72, 26, 80]], ['nightmare', 'portal', 85, 44, 124, 4]],
  war: [['orkwarrior', 'token', 33, 70, 104, 0, [6, 30, 70]], ['spore', 'token', 56, 40, 92, 2, [40, 4, 58]], ['koboldleader', 'token', 73, 54, 104, 4, [74, 34, 70]],
    [npcPicture('headicon_npc_cannon1'), 'token', 7, 60, 112, 1], [npcPicture('headicon_npc_ballista'), 'token', 21, 40, 104, 5], ['orcbaby', 'token', 84.5, 30, 92, 3]],
};

/**
 * The map most players are on, with its players (scenes.js playersByMap); undefined when nobody is online. Of two maps as
 * busy the one of the kind this browser saw last comes first, so the page does not flip between them.
 */
function busiestMap(players) {
  const last = lastKind();
  return playersByMap(players).sort((a, b) => b.players.length - a.players.length || (b.kind === last) - (a.kind === last))[0];
}

/** A player standing in the scene (house, rope, tree trunk, bubble, flag: scenes.css), a link to the public profile. */
function homePlayer(p, index, count, kind) {
  const node = link('/profiles/' + encodeURIComponent(p.name), { class: 'pl' + (index >= 2 && count > 3 ? ' wide-only' : '') },
    h('em', null, p.name), h('span', { class: 'bx h' + (index % 4 + 1) }, face(p.avatar, p.name)), h('i', { class: 'st' }));
  const height = homeHeights[kind];
  const phone = homePhonePlaces[count > 3 ? 2 : count][index];
  const at = { x: homePlaces[count][index] + '%', y: height.at[index] + 'px', d: `-${index * 2}s`, px: (phone ?? 50) + '%', n: index };
  for (const [name, value] of Object.entries(at)) node.style.setProperty('--' + name, value);
  return node;
}

/** What the page says under the server's name. */
function homeLine(players, busy) {
  if (!busy) return 'Nobody is in the world yet. Be the first today.';
  const all = players.length, here = busy.players.length;
  if (all === here) return all === 1 ? `1 adventurer online, in ${busy.map}` : `${num(all)} adventurers online, all in ${busy.map}`;
  return `${num(all)} adventurers online, ${num(here)} of them in ${busy.map}`;
}

/** The sign with the busiest map: its name, its monsters' levels, its players and its shape. */
function homeBoard(busy, detail) {
  if (!busy) return null;
  const map = detail?.map || detail;
  const levels = busy.kind === 'town' ? 'Town' : map?.maxLevel ? `Lv ${map.minLevel}–${map.maxLevel}` : null;
  const more = busy.players.length - homeCrowd;
  return h('aside', { class: 'board' }, h('div', { class: 'k' }, 'Busiest right now'), h('div', { class: 'nm' }, busy.map),
    h('div', { class: 'lv' }, levels && [h('span', null, levels), ' · '],
      h('span', null, busy.players.length === 1 ? '1 adventurer' : `${num(busy.players.length)} adventurers`)),
    more > 0 && h('div', { class: 'lv' }, `and ${num(more)} more`),
    mapShape(busy.image), busy.mapId && link('/maps/' + busy.mapId, { class: 'go' }, 'See this map'));
}

function homeScenery(kind) {
  if (kind === 'war') return [h('div', { class: 'terr' }, mapShape('/img/maps/sc_gvg_lingtuzhan_001_1_pathfind.png')), h('div', { class: 'war-plan' })];
  if (kind !== 'sea') return null;
  return h('div', { class: 'bubs' }, Array.from({ length: 16 }, (_, i) => {
    const bubble = h('i');
    const size = 8 + i * 7 % 22;
    for (const [name, value] of Object.entries({ left: i * 37 % 100 + '%', width: size + 'px', height: size + 'px', 'animation-duration': 9 + i * 5 % 11 + 's', 'animation-delay': `-${i * 3 % 17}s` }))
      bubble.style.setProperty(name, value);
    return bubble;
  }));
}

/** The event open now, else the next one (pages/events.js occurrences); null when the week has none. */
function nextEvent(events) {
  const now = Date.now();
  const timed = occurrences(events?.events || []).filter(o => new Date(o.time.end) > now && new Date(o.time.end) - new Date(o.time.start) < 86400000 - 60000);
  if (!timed.length) return null;
  const { event, time } = timed[0];
  return new Date(time.start) <= now ? `${event.name} is open now` : `${event.name} starts at ${localTime(time.start)}`;
}

/** Today's four things to do on the site, each a card of the scene (a mine cart, a pyramid's step, a stall). */
function homeToday(checkin, events) {
  const next = nextEvent(events);
  const tiles = [
    ['/account/checkin', kafraPicture, 'Daily check-in', checkin ? (checkin.checkedIn ? 'Checked in today' : 'Not checked in today') : 'Earn Kafra Points every day'],
    ['/events', monsterPicture('poring'), 'Event calendar', next || 'Today and the week ahead'],
    ['/market', '/img/items/item_1.png', 'Market', 'What players are selling'],
    ['/shop', '/img/items/item_3.png', 'Kafra Shop', 'Crystals and special packs'],
  ];
  return h('section', null, h('h2', null, 'Things to do today'), h('div', { class: 'act' }, tiles.map(([href, picture, title, line]) =>
    link(href, { class: 'c' }, h('img', { src: picture, alt: '', onerror: e => e.target.remove() }), h('h3', null, title), h('small', null, line)))));
}

const homeRow = (picture, name, line, value) => h('li', { class: 'row' }, picture, h('div', { class: 'g' }, name, h('small', null, line)), value && h('b', { class: 'n' }, value));

function homeColumns(news, level, mvps) {
  const more = (href, text) => link(href, { class: 'go' }, text);
  return h('div', { class: 'cols' },
    h('section', { class: 'c' }, h('img', { class: 'peek', src: monsterPicture('poring'), alt: '', onerror: e => e.target.remove() }), h('h2', null, 'News'),
      news.length ? h('ul', { class: 'news' }, news.map(n => h('li', null, link('/news', { translate: 'no' }, n.title), h('small', null, day(n.published)))))
        : h('p', null, 'No news yet'), more('/news', 'All news')),
    h('section', { class: 'c' }, h('h2', null, 'Top levels'),
      h('ul', null, level.rows.slice(0, 5).map(r => homeRow(face(r.avatar, r.name), link('/profiles/' + encodeURIComponent(r.name), { class: 'who' }, r.name), r.class, `Lv ${r.level}`))),
      more('/rankings', 'Rankings')),
    h('section', { class: 'c' }, h('h2', null, 'Bosses'),
      h('ul', null, mvps.slice(0, 5).map(m => homeRow(thumb(m.monster.icon, m.monster.name, 'mob-icon'), link('/monsters/' + m.monster.id, { class: 'who' }, m.monster.name), m.map,
        m.state === 'alive' ? 'Out now' : m.nextSpawn ? localTime(m.nextSpawn) : '-'))),
      more('/mvps', 'MVP timers')));
}

async function homePage() {
  const quiet = path => api('GET', path).catch(() => null);
  const [status, online, news, level, mvps, events, checkin] = await Promise.all([api('GET', '/api/status'), api('GET', '/api/online'),
    quiet('/api/news?limit=4'), quiet('/api/rankings/level'), quiet('/api/mvps'), quiet('/api/events'),
    state.session?.account ? quiet('/api/account/checkin') : null]);
  const busy = busiestMap(online.players);
  const kind = busy ? busy.kind : 'meadow';
  const detail = busy?.mapId ? await quiet('/api/maps/' + busy.mapId) : null;
  if (location.pathname !== '/') return null;
  rememberKind(kind);
  homeScene(kind);
  const crowd = busy ? busy.players.slice(0, homeCrowd) : [];
  return h('div', { class: 'home' },
    h('section', { class: 'home-scene' },
      h('div', { class: 'crowd' }, homeScenery(kind), crowd.map((p, i) => homePlayer(p, i, crowd.length, kind)), homeCasts[kind].map(mob)),
      h('div', { class: 'wrap' },
        h('div', { class: 'say' }, h('h1', { translate: 'no' }, status.name), status.tagline && h('p', { translate: 'no' }, status.tagline),
          h('p', null, homeLine(online.players, busy)),
          status.download ? h('a', { class: 'cta', href: status.download, download: true }, 'Download the launcher')
            : link('/online', { class: 'cta' }, "Who's online")),
        homeBoard(busy, detail))),
    h('div', { class: 'home-body wrap' }, homeToday(checkin, events), homeColumns(news?.news || [], level || { rows: [] }, mvps?.mvps || [])));
}
