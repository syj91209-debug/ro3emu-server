// The homepage: the kind of map most players are on right now, with those players in it, then what there is to do today,
// the news, the level board and the field bosses. Built on app.js, scenes.js and pages/database.js.
'use strict';

routes.push([/^\/$/, homePage, 'home']);

/** The most players a scene shows; the board names how many more there are. */
const homeCrowd = 4;

/** Where the players stand, by how many there are (left in %), and how high above the scene's lower edge. */
const homePlaces = { 1: [53], 2: [46, 60], 3: [43, 53.5, 64], 4: [41, 49.4, 57.8, 66.2] };
const homePhonePlaces = { 1: [50], 2: [30, 70], 3: [19, 50, 81], 4: [28, 72, 0, 0] };
const homeHeights = [118, 176, 104, 196];

const homeCasts = {
  town: [[kafraPicture, 'stand', 6.5, 52, 82, 0, [6, 30, 62]], [catPicture, 'stand', 16, 40, 98, 1, [74, 30, 72]], ['picky1', 'walk', 27, 34, 62, 0.4], [cookPicture, 'stand', 47.5, 20, 78, 2], ['poring', 'walk', 57, 30, 70, 0.5]],
  meadow: [['poring', 'walk', 6, 50, 112, 0, [6, 34, 72]], ['lunatic', 'stand', 23, 44, 88, 0.2], ['poporing', 'stand', 32.5, 84, 70, 0.8, [76, 44, 60]], ['drops', 'walk', 43, 28, 82, 0.5], ['marin', 'stand', 60, 34, 84, 0.9], ['picky1', 'stand', 95, 200, 40, 1.2]],
  mine: [['martin', 'stand', 5, 50, 138, 0.2, [4, 34, 84]], ['skelworker', 'walk', 18, 62, 84, 0], ['tarou', 'stand', 35, 52, 82, 0.7], ['giearth', 'stand', 47.5, 20, 70, 0.4, [74, 34, 66]], ['cramp', 'stand', 60, 32, 98, 0.9]],
  sand: [['minorous', 'stand', 4, 44, 214, 0, [2, 30, 118]], ['mummy', 'walk', 21, 92, 84, 1], ['matyr', 'stand', 31, 30, 112, 2, [68, 34, 92]], ['mutantverit', 'stand', 47, 16, 100, 3.4], ['drainliar', 'fly', 90, 330, 72, 4]],
  sea: [['swordfish', 'swim', 6, 78, 150, 2, [4, 50, 88]], ['marina', 'swim', 23, 128, 88, 0], ['phen', 'swim', 28, 26, 104, 3, [68, 60, 84]], ['marc', 'swim', 46, 18, 66, 1], ['megalodon', 'swim', 84, 300, 132, 4], ['hydra', 'stand', 60, 26, 80, 4]],
  forest: [['spore', 'walk', 5, 54, 118, 0, [4, 34, 76]], ['snake', 'stand', 20, 48, 82, 1], ['coco', 'stand', 30, 54, 108, 2, [70, 34, 82]], ['horn', 'stand', 46, 30, 104, 3], ['wormtail', 'stand', 60, 26, 84, 4]],
  magic: [['deviruchi', 'stand', 6, 54, 126, 1, [4, 34, 78]], ['whisper', 'fly', 20, 150, 92, 0], ['nightmare', 'stand', 29.5, 40, 96, 3], ['marionette', 'stand', 48.5, 24, 54, 2, [76, 34, 66]], ['whisper', 'fly', 90, 330, 66, 3], ['windghost', 'stand', 59.5, 24, 78, 4]],
  war: [['orkwarrior', 'walk', 5, 52, 148, 0, [2, 34, 92]], [npcPicture('headicon_npc_cannon1'), 'stand', 22, 44, 142, 1], ['koboldleader', 'stand', 34.5, 14, 90, 4], [npcPicture('headicon_npc_raven1'), 'stand', 46, 14, 108, 5], ['orcbaby', 'stand', 60, 24, 84, 3, [72, 34, 72]]],
};

/** Who looks over the top of the sign. */
const homePerch = { town: 'picky1', meadow: 'poring', mine: 'thiefbug1', sand: 'scorpion', sea: 'crab', forest: 'rodafrog', magic: 'deviling', war: 'kobold1' };

/**
 * The map most players are on, with its players (scenes.js playersByMap); undefined when nobody is online. Of two maps as
 * busy the one of the kind this browser saw last comes first, so the page does not flip between them.
 */
function busiestMap(players) {
  const last = lastKind();
  return playersByMap(players).sort((a, b) => b.players.length - a.players.length || (b.kind === last) - (a.kind === last))[0];
}

/** A player in the scene: the head in the scene's frame over a light on the ground, a link to the public profile. */
function homePlayer(p, index, count) {
  const node = link('/profiles/' + encodeURIComponent(p.name), { class: 'pl' + (index >= 2 && count > 3 ? ' wide-only' : '') },
    h('span', { class: 'float' }, medal(p.avatar, p.name), h('em', { translate: 'no' }, p.name)), h('i', { class: 'st' }));
  const at = { x: homePlaces[count][index] + '%', y: homeHeights[index] + 'px', d: `-${index * 1.7}s`, px: homePhonePlaces[count][index] + '%' };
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

/** The sign with the busiest map: its shape, its name, its monsters' levels and its players. */
function homeBoard(busy, detail) {
  if (!busy) return null;
  const map = detail?.map || detail;
  const levels = busy.kind === 'town' ? 'Town' : map?.maxLevel ? `Lv ${map.minLevel}–${map.maxLevel}` : null;
  const more = busy.players.length - homeCrowd;
  const perch = h('span', { class: 'perch', 'aria-hidden': 'true' }, moving(monsterPicture(homePerch[busy.kind])));
  return h('aside', { class: 'board' }, perch, mapShape(busy.image), h('div', { class: 'g' },
    h('div', { class: 'k' }, 'Busiest right now'), h('div', { class: 'nm' }, busy.map),
    h('div', { class: 'lv' }, levels && [h('span', null, levels), ' · '],
      h('span', null, busy.players.length === 1 ? '1 adventurer' : `${num(busy.players.length)} adventurers`)),
    more > 0 && h('div', { class: 'lv' }, `and ${num(more)} more`),
    busy.mapId && link('/maps/' + busy.mapId, { class: 'go' }, 'See this map')));
}

/** The event open now, else the next one (pages/events.js occurrences); null when the week has none. */
function nextEvent(events) {
  const now = Date.now();
  const timed = occurrences(events?.events || []).filter(o => new Date(o.time.end) > now && new Date(o.time.end) - new Date(o.time.start) < 86400000 - 60000);
  if (!timed.length) return null;
  const { event, time } = timed[0];
  return new Date(time.start) <= now ? `${event.name} is open now` : `${event.name} starts at ${localTime(time.start)}`;
}

/** Today's four things to do on the site, each a card of the scene with somebody of the game on it. */
function homeToday(checkin, events) {
  const next = nextEvent(events);
  const tiles = [
    ['/account/checkin', 'town', kafraPicture, 'Daily check-in', checkin ? (checkin.checkedIn ? 'Checked in today' : 'Not checked in today') : 'Earn Kafra Points every day'],
    ['/events', 'fields', monsterPicture('poring'), 'Event calendar', next || 'Today and the week ahead'],
    ['/market', 'market', catPicture, 'Market', 'What players are selling'],
    ['/shop', 'mine', monsterPicture('mimic'), 'Kafra Shop', 'Crystals and special packs'],
  ];
  return h('section', null, h('h2', null, 'Things to do today'), h('div', { class: 'act' }, tiles.map(([href, place, picture, title, line]) =>
    link(href, { class: 'c' }, h('span', { class: 'who-is at-' + place }, moving(picture)), h('h3', null, title), h('small', null, line)))));
}

const homeRow = (picture, name, line, value) => h('li', { class: 'row' }, picture, h('div', { class: 'g' }, name, h('small', null, line)), value && h('b', { class: 'n' }, value));

function homeColumns(news, level, mvps) {
  const more = (href, text) => link(href, { class: 'go' }, text);
  return h('div', { class: 'cols' },
    h('section', { class: 'c' }, h('span', { class: 'peek' }, moving(monsterPicture('poring'))), h('h2', null, 'News'),
      news.length ? h('ul', { class: 'news' }, news.map(n => h('li', null, link('/news', { translate: 'no' }, n.title), h('small', null, day(n.published)))))
        : h('p', null, 'No news yet'), more('/news', 'All news')),
    h('section', { class: 'c' }, h('h2', null, 'Top levels'),
      h('ul', null, level.rows.slice(0, 5).map(r => homeRow(r.rank <= 3 ? medal(r.avatar, r.name, 'p' + r.rank) : face(r.avatar, r.name), link('/profiles/' + encodeURIComponent(r.name), { class: 'who' }, r.name), r.class, `Lv ${r.level}`))),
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
      h('div', { class: 'crowd' }, crowd.map((p, i) => homePlayer(p, i, crowd.length)), homeCasts[kind].map(mob)),
      h('div', { class: 'wrap' },
        h('div', { class: 'say' }, h('h1', { translate: 'no' }, status.name), status.tagline && h('p', { translate: 'no' }, status.tagline),
          h('p', null, homeLine(online.players, busy)),
          status.download ? h('a', { class: 'cta', href: status.download, download: true }, 'Download the launcher')
            : link('/online', { class: 'cta' }, "Who's online")),
        homeBoard(busy, detail))),
    h('div', { class: 'home-body wrap' }, homeToday(checkin, events), homeColumns(news?.news || [], level || { rows: [] }, mvps?.mvps || [])));
}
