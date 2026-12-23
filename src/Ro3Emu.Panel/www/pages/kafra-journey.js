// The Kafra Journey 卡普拉环游之旅 (/shop/journey, docs/systems/kafra-journey.md): the crystals an account tops up carry it
// along a road of stations, trip after trip. The player claims each station's goods in order, for the character they
// choose; a claim may bring a Poring along, and the stations it blesses draw more from their pools. The page names
// a pool's goods but no chance (owner decision 2026-12-23). The claim names the station shown (place), so the same request sent again gives nothing twice.
// card, body, facts … come from app.js, thumb from database.js, svg from territory.js, busy from admin-tools.js,
// shopPicker from kafra-shop.js, lazyCard from admin-characters.js.
'use strict';

routes.push([/^\/shop\/journey$/, () => kafraJourneyPage(), 'shop']);

const poringPicture = '/img/monsters/headicon_monster_poring.png';

/** A station's name: its number, the last one's own. */
const journeyStation = (number, last) => number === last ? 'Last station' : `Station ${num(number)}`;
const journeyGoodsText = goods => goods.map(g => `${g.name} ×${num(g.count)}`).join(' · ');

const journeyGoods = goods => h('ul', { class: 'journey-goods' }, goods.map(g => h('li', null, thumb(g.icon, g.name, 'q5'),
  h('span', { class: 'journey-good', translate: 'no' }, g.name), h('b', { class: 'num' }, `×${num(g.count)}`))));
const journeyTickets = count => count > 0 && h('p', { class: 'journey-tickets' }, icon('tag'), `Kafra ticket ×${num(count)}`);
const journeyPoring = () => h('img', { class: 'journey-poring', src: poringPicture, alt: '', onerror: e => e.target.remove() });

/** The road, and the part of its drawing that shows. */
const journeyRoad = { width: 1180, top: 60, height: 160, d: 'M40 190C150 40 250 60 330 110S480 215 590 150 760 40 860 100 1010 200 1130 110' };

/** The road of the trip: walked as far as the crystals carry it, each station standing where its crystals are. */
function journeyMap(s) {
  const last = s.stations.length, length = s.stations[last - 1].crystals;
  const line = kind => svg('path', { class: kind, d: journeyRoad.d, pathLength: 100 });
  const road = line('road'), walked = line('walked');
  const share = Math.min(100, s.progress * 100 / length);
  walked.style.strokeDasharray = `${share} 200`;
  if (share === 0) walked.style.display = 'none';
  const total = road.getTotalLength();
  const stops = s.stations.map((station, i) => {
    const at = road.getPointAtLength(total * station.crystals / length);
    const stop = h('li', { class: `journey-stop ${station.state}` },
      h('span', { class: 'journey-disc' }, i === last - 1 ? icon('flag') : thumb(station.goods[i % station.goods.length].icon, station.goods[0].name, 'q5', 'lg'),
        station.blessed && journeyPoring()),
      h('span', { class: 'journey-label' }, h('b', null, journeyStation(i + 1, last)), h('small', { class: 'num' }, num(station.crystals))));
    stop.style.left = at.x * 100 / journeyRoad.width + '%';
    stop.style.top = (at.y - journeyRoad.top) * 100 / journeyRoad.height + '%';
    return stop;
  });
  return h('div', { class: 'journey-map' },
    svg('svg', { viewBox: `0 ${journeyRoad.top} ${journeyRoad.width} ${journeyRoad.height}`, 'aria-hidden': 'true' }, road, walked), h('ol', null, stops));
}

/** One station's card: its goods, what the blessing added, and its button or what is missing. */
function journeyTile(s, station, i, claim) {
  const missing = station.crystals - s.progress;
  let foot;
  if (station.state === 'claimed') foot = h('b', { class: 'journey-done' }, 'Claimed');
  else if (station.state === 'ready') {
    foot = h('button', { type: 'button', class: 'btn accent sm', disabled: !claim }, h('i', { class: 'spin' }), 'Claim');
    if (claim) foot.addEventListener('click', () => claim(foot));
  } else foot = h('span', { class: 'hint' }, station.state === 'waiting' ? 'Claim the station before it first' : `${num(missing)} crystals to go`);
  return h('div', { class: `journey-tile ${station.state}` },
    h('div', { class: 'journey-tile-head' }, h('h3', null, journeyStation(i + 1, s.stations.length)),
      station.won ? chip('event', 'A Poring came') : station.blessed ? chip('event', 'Blessed') : null),
    journeyGoods(station.goods), journeyTickets(station.tickets),
    station.extra.length > 0 && [h('span', { class: 'label' }, 'The Poring added'), journeyGoods(station.extra)],
    station.blessed && station.state !== 'claimed' && h('p', { class: 'journey-bonus' }, `${num(s.extraDraws)} more draws`),
    h('div', { class: 'journey-foot' }, foot));
}

/** What the claim just made gave, over the road; the Poring hops when it came along. */
function journeyResult(stop, last) {
  const news = !stop.won ? null : stop.station === last ? 'The Poring is coming along: your whole next trip is blessed!'
    : 'A Poring hopped onto your luggage: the rest of this trip is blessed!';
  return h('div', { class: 'journey-result' + (stop.won ? ' won' : ''), role: 'status' },
    stop.won && journeyPoring(),
    h('div', null, h('b', null, `Trip ${num(stop.trip)}`, ' · ', journeyStation(stop.station, last)),
      news && h('p', { class: 'journey-news' }, news),
      h('p', null, h('span', { translate: 'no' }, journeyGoodsText(stop.goods))),
      stop.extra.length > 0 && h('p', null, 'The Poring added', ' ', h('b', { translate: 'no' }, journeyGoodsText(stop.extra))),
      journeyTickets(stop.tickets),
      h('p', { class: 'hint' }, `Mailed to ${stop.character}.`)));
}

/** When a Poring is next certain; null while one is along or when that never happens. */
function journeyPity(s) {
  if (s.blessed || s.tripsToPity == null) return null;
  if (s.tripsToPity === 0) return 'The first station of this trip is sure to bring a Poring.';
  return s.tripsToPity === 1 ? '1 more trip without one, and a Poring is sure to come.'
    : `${num(s.tripsToPity)} more trips without one, and a Poring is sure to come.`;
}

function journeyBlessing(s) {
  const pity = journeyPity(s);
  return card('The Poring\'s blessing', null, body(h('div', { class: 'journey-blessing' }, journeyPoring(), h('div', null,
    h('p', null, `Each station you claim may bring a Poring along. Every station it blesses draws ${num(s.extraDraws)} more times from its own pool.`),
    s.blessed ? h('b', null, 'Your next station is blessed.') : pity && h('b', null, pity)))));
}

/** What each station's pool holds. */
function journeyPools(s) {
  return card('What a blessed station draws', null, body(h('div', { class: 'journey-pools' }, s.stations.map((station, i) =>
    h('section', null, h('h3', null, journeyStation(i + 1, s.stations.length)),
      journeyGoods(station.pool)))),
  h('p', { class: 'hint' }, 'A Poring won at a station blesses the rest of its trip; won at the last station, the whole next trip. While one is along only the last station can bring another.')));
}

function journeyLog(s) {
  if (!s.history.length) return body(h('p', { class: 'hint' }, 'No station claimed yet.'));
  const last = s.stations.length;
  return table([
    { label: 'Station', value: e => [journeyStation(e.station, last), h('span', { class: 'sub' }, `Trip ${num(e.trip)}`)] },
    { label: 'Rewards', grow: true, value: e => h('div', { class: 'journey-row' }, h('span', { translate: 'no' }, journeyGoodsText(e.goods)),
      e.extra.length > 0 && h('span', { class: 'sub' }, 'The Poring added', ' ', h('span', { translate: 'no' }, journeyGoodsText(e.extra))),
      e.tickets > 0 && h('span', { class: 'sub' }, `Kafra ticket ×${num(e.tickets)}`)) },
    { label: 'Character', opt: true, value: e => h('span', { translate: 'no' }, e.character || '-') },
    { label: 'Time', opt: true, value: e => stamp(e.time) },
  ], s.history, { short: true });
}

/** The trip: its road, the character the goods go to, the stations; <draw> draws the page again after a claim. */
function journeyTrip(s, draw, result, character) {
  const last = s.stations.length, length = s.stations[last - 1].crystals;
  const picker = s.characters.length ? shopPicker(s.characters) : null;
  if (picker && character) picker.querySelector('select').value = String(character);
  const ask = h('div', { class: 'journey-ask' }, result && journeyResult(result, last));
  const claim = picker && (async button => {
    const chosen = Number(picker.querySelector('select').value);
    try {
      const done = await busy(button, () => api('POST', '/api/account/journey', { character: chosen, place: s.place }));
      draw(done.state, done.stop, chosen);
    } catch (e) { ask.replaceChildren(h('p', { class: 'form-error', role: 'alert' }, e.message)); }
  });
  return h('section', { class: 'card journey' },
    h('div', { class: 'card-head' }, h('h2', null, `Trip ${num(s.trip)}`),
      h('b', { class: 'journey-progress num' }, `${num(s.progress)} / ${num(length)} crystals`)),
    body(ask, journeyMap(s),
      h('div', { class: 'journey-bar' }, picker || h('p', { class: 'hint' }, 'Create a character in the game first: the goods are mailed to it.'),
        s.unclaimed > 1 && h('p', { class: 'hint' }, `${num(s.unclaimed)} stations are waiting for you.`)),
      h('div', { class: 'journey-tiles' }, s.stations.map((station, i) => journeyTile(s, station, i, claim)))));
}

/** What the player has: their tickets and the crystals counted so far. */
function journeyPurse(s) {
  return card('Kafra tickets', null, body(
    h('p', { class: 'journey-purse' }, icon('tag'), h('b', { class: 'num' }, num(s.tickets))),
    h('p', { class: 'hint' }, 'A later event will take the tickets.'),
    facts([['Crystals counted', h('span', { class: 'num' }, num(s.crystals))]]),
    link('/shop', { class: 'btn secondary sm' }, icon('coins'), 'Get Sacred Crystals')));
}

async function kafraJourneyPage() {
  const host = h('div', { class: 'grid' });
  const draw = (s, result, character) => host.replaceChildren(...(!s.open
    ? [h('div', { class: 'span-12' }, card(null, null, emptyState('flag', 'The Kafra Journey has not set off', 'It is not open on this server now.')))]
    : [h('div', { class: 'span-12' }, s.finished ? card(null, null, emptyState('flag', 'Every trip is made', 'You have claimed every station there is.'))
      : journeyTrip(s, draw, result, character)),
    h('div', { class: 'span-8' }, journeyBlessing(s)), h('div', { class: 'span-4' }, journeyPurse(s)),
    h('div', { class: 'span-12' }, journeyPools(s)), h('div', { class: 'span-12' }, card('Stations claimed', null, journeyLog(s)))]));
  draw(await api('GET', '/api/account/journey'));
  return [pageHead({ crumbs: [{ href: '/', label: 'Home' }, { href: '/shop', label: 'Kafra Shop' }, { label: 'Kafra Journey' }], title: 'Kafra Journey',
    subtitle: 'The Sacred Crystals you top up carry you along the road. Only a package\'s own crystals count, without its bonus; the top-ups of before count too.' }), host];
}

adminAccountCards.push(account => lazyCard('Kafra Journey', null, async () => {
  const s = await api('GET', `/api/admin/accounts/${encodeURIComponent(account.name)}/journey`);
  if (!s.open) return body(h('p', { class: 'hint' }, 'It is not open on this server now.'));
  return h('div', null, body(facts([['Trip', num(s.trip)], ['Crystals counted', num(s.crystals)], ['Stations to claim', num(s.unclaimed)],
    ['Kafra tickets', num(s.tickets)]])), journeyLog(s));
}));
