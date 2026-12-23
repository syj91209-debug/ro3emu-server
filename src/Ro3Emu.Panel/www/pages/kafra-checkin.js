// The daily check-in (docs/systems/kafra-points.md): on its page in the player's account area (/account/checkin) they
// check in once a game day, steady or floating, and may set a value below the base back to it for points; the overview
// shows what today's check-in pays, and an account's admin page shows the check-in without the buttons. lazyCard comes from admin-characters.js, svg from territory.js, busy from admin-tools.js.
'use strict';

const checkInKinds = { stable: 'Steady', float: 'Floating', reset: 'Reset' };

/** A change in hundredths of a percent: "+1%", "-2.5%", "0%". */
const checkInPercent = bp => (bp > 0 ? '+' : '') + (bp / 100).toFixed(2).replace(/\.?0+$/, '') + '%';

/** One log row as the chart's hover text shows it. */
function checkInText(e) {
  return e.kind === 'reset' ? `${e.day}: reset for ${num(-e.points)} points, value ${num(e.valueAfter)}`
    : `${e.day}: ${checkInKinds[e.kind] || e.kind} ${checkInPercent(e.change)}, paid ${num(e.points)}, value ${num(e.valueAfter)}`;
}

/**
 * The value each check-in of the last days left, oldest first, as one line over a dashed line at the base: inline SVG,
 * one series, the dates at its ends and a hover text on each point. Null with fewer than two points.
 */
function checkInChart(s) {
  const log = s.history.slice().reverse();
  if (log.length < 2) return null;
  const W = 360, H = 132, L = 52, R = 10, T = 10, B = 24;
  const lo = Math.min(s.baseValue, ...log.map(e => e.valueAfter)), hi = Math.max(s.baseValue, ...log.map(e => e.valueAfter));
  const margin = Math.max(1, Math.round((hi - lo) * 0.1));
  const y0 = Math.max(0, lo - margin), y1 = hi + margin;
  const x = i => L + i / (log.length - 1) * (W - L - R);
  const y = v => T + (1 - (v - y0) / Math.max(1, y1 - y0)) * (H - T - B);
  const grid = [y0, y1].map(v => [svg('line', { class: 'grid-line', x1: L, x2: W - R, y1: y(v), y2: y(v) }),
    svg('text', { class: 'axis', x: L - 8, y: y(v) + 4, 'text-anchor': 'end' }, num(Math.round(v)))]);
  const base = [svg('line', { class: 'base-line', x1: L, x2: W - R, y1: y(s.baseValue), y2: y(s.baseValue) }),
    svg('text', { class: 'axis', x: L - 8, y: y(s.baseValue) + 4, 'text-anchor': 'end' }, num(s.baseValue))];
  const line = svg('path', { class: 'line', d: 'M' + log.map((e, i) => `${x(i)},${y(e.valueAfter)}`).join('L') });
  const dots = log.map((e, i) => svg('g', null, svg('title', null, checkInText(e)),
    svg('circle', { class: 'hit', cx: x(i), cy: y(e.valueAfter), r: 9 }), svg('circle', { class: 'dot', cx: x(i), cy: y(e.valueAfter), r: 3.5 })));
  const axis = [svg('text', { class: 'axis', x: L, y: H - 6 }, log[0].day),
    svg('text', { class: 'axis', x: W - R, y: H - 6, 'text-anchor': 'end' }, log[log.length - 1].day)];
  return svg('svg', { class: 'chart checkin-chart', viewBox: `0 0 ${W} ${H}`, role: 'img', 'aria-label': 'Check-in value, last 30 days' },
    grid, base, line, dots, axis);
}

function checkInLog(history, rows = 10) {
  if (!history.length) return body(h('p', { class: 'hint' }, 'No check-ins yet.'));
  return table([
    { label: 'Day', value: e => mono(e.day) },
    { label: 'Check-in', grow: true, value: e => [checkInKinds[e.kind] || e.kind, e.kind === 'reset' ? null : [' ', h('span', { class: 'muted' }, checkInPercent(e.change))]] },
    { label: 'Points', num: true, value: e => (e.points > 0 ? '+' : '') + num(e.points) },
    { label: 'Value', num: true, opt: true, value: e => num(e.valueAfter) },
  ], history.slice(0, rows), { short: true });
}

function checkInFacts(s) {
  const today = s.checkedIn ? s.history.find(e => e.kind !== 'reset') : null;
  return facts([
    [s.checkedIn ? 'Tomorrow\'s check-in pays' : 'Today\'s check-in pays', h('b', { class: 'num' }, num(s.value))],
    today ? ['Today', [checkInKinds[today.kind], ' ', h('span', { class: 'num' }, `${checkInPercent(today.change)} · +${num(today.points)}`)]]
      : ['Today', s.checkedIn ? 'Checked in' : 'Not checked in yet'],
    ['Balance', h('span', { class: 'num' }, num(s.balance))]]);
}

/** One of the two check-ins: its change, the value it leaves and its button. */
function checkInMode(title, change, after, onclick) {
  const button = h('button', { type: 'button', class: 'btn accent sm' }, h('i', { class: 'spin' }), 'Check in');
  button.addEventListener('click', () => onclick(button));
  return h('div', { class: 'checkin-mode' }, h('b', null, title), h('span', { class: 'checkin-change num' }, change),
    h('span', { class: 'hint' }, 'Tomorrow pays', ' ', h('span', { class: 'num' }, after)), button);
}

function checkInConfirm(host, message) {
  return new Promise(resolve => {
    const done = answer => { box.remove(); resolve(answer); };
    const box = h('div', { class: 'confirm calm', role: 'alertdialog', 'aria-live': 'assertive' }, h('p', null, icon('coins'), message),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn danger sm', onclick: () => done(true) }, 'Reset'),
        h('button', { type: 'button', class: 'btn secondary sm', onclick: () => done(false) }, 'Cancel')));
    host.replaceChildren(box);
    box.querySelector('button').focus();
  });
}

/** The two check-ins, or the reset, with what they do; posts and draws the card again with the answer. */
function checkInActions(s, redraw) {
  const ask = h('div', { class: 'checkin-ask' });
  const post = async (button, path, payload, said) => {
    try {
      const result = await busy(button, () => api('POST', path, payload));
      toast(said(result));
      redraw(result.state);
    } catch (e) { ask.replaceChildren(h('p', { class: 'form-error', role: 'alert' }, e.message)); }
  };
  const checkIn = mode => button => post(button, '/api/account/checkin', { mode },
    r => `Checked in for ${num(r.points)} Kafra Points. The value changed by ${checkInPercent(r.change)}.`);
  const modes = s.checkedIn ? null : [h('div', { class: 'checkin-modes' },
    checkInMode('Steady', checkInPercent(s.stableChange), num(s.stableNext), checkIn('stable')),
    checkInMode('Floating', `${checkInPercent(s.floatLow * 100)} ~ ${checkInPercent(s.floatHigh * 100)}`,
      `${num(s.floatNextLow)} - ${num(s.floatNextHigh)}`, checkIn('float'))),
  h('p', { class: 'hint' }, 'A check-in pays the value, rounded down, in Kafra Points; then the value changes as you chose. Your floating range is your own and changes each day at 05:00.')];
  let reset = null;
  if (s.canReset) {
    const short = s.balance < s.resetCost;
    const button = h('button', { type: 'button', class: 'btn secondary sm', disabled: short }, h('i', { class: 'spin' }), short ? 'Not enough points' : 'I quit, cash me out');
    button.addEventListener('click', async () => {
      if (!await checkInConfirm(ask, `Pay ${num(s.resetCost)} Kafra Points to set the value back to ${num(s.baseValue)}?`)) return;
      await post(button, '/api/account/checkin/reset', {}, r => `The value is back to ${num(s.baseValue)}. ${num(r.state.balance)} points left.`);
    });
    reset = h('div', { class: 'checkin-reset' }, h('p', { class: 'hint' }, `Below ${num(s.baseValue)}: set the value back to it for ${num(s.resetCost)} Kafra Points.`), button);
  }
  return [ask, modes, reset];
}

/** Today's check-in for state <s>: what it pays, why it is closed, and (with <draw>, the player's own page) its buttons. */
function checkInToday(s, draw) {
  const open = s.open && s.eligible;
  const note = !s.open ? 'The daily check-in is not open on this server now.'
    : !s.eligible ? 'Create a character in the game first: the check-in is for accounts that play.' : null;
  return [checkInFacts(s), note && h('p', { class: 'hint' }, note), draw && open ? checkInActions(s, draw) : null];
}

/** The admin page's card content for state <s>: today's check-in, the chart and the latest log, without buttons. */
function checkInBody(s) {
  return h('div', null, body(checkInToday(s), checkInChart(s)), checkInLog(s.history));
}

registerAccountPage({ id: 'checkin', label: 'Daily check-in', icon: 'calendar', path: '/account/checkin', pattern: /^\/account\/checkin$/, page: checkInPage, order: 10 });

/** The player's check-in page: today's check-in beside the value's chart, every check-in under them; drawn again after one. */
async function checkInPage() {
  const host = h('div', { class: 'grid' });
  const draw = s => host.replaceChildren(
    h('div', { class: 'span-5' }, card('Today', null, body(checkInToday(s, draw)))),
    h('div', { class: 'span-7' }, card('Last 30 days', null, body(checkInChart(s)))),
    h('div', { class: 'span-12' }, card('Check-ins', null, checkInLog(s.history, s.history.length))));
  draw(await api('GET', '/api/account/checkin'));
  return accountLayout('checkin', accountHead('Daily check-in', { actions: densityToggle() }), host);
}

/** The overview's figure: what today's check-in pays and the way to it; none while the check-in is closed. */
accountTiles.push([20, () => lazyTile(async () => {
  const s = await api('GET', '/api/account/checkin');
  if (!s.open) return null;
  return kpi(s.checkedIn ? 'Tomorrow\'s check-in pays' : 'Today\'s check-in pays', 'calendar', num(s.value), 'points',
    !s.eligible ? 'Create a character in the game first'
      : s.checkedIn ? 'Checked in today' : link('/account/checkin', { class: 'btn accent sm' }, 'Go to check-in'));
})]);

adminAccountCards.push(account => lazyCard('Daily check-in', null, async () =>
  checkInBody(await api('GET', `/api/admin/accounts/${encodeURIComponent(account.name)}/checkin`))));
