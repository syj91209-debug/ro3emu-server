// Kafra Points (docs/systems/kafra-points.md): the wallet's page in the player's account area (/account/points) with its
// figure and latest changes on the overview, and the wallet on an account's admin page with the grant form (GMs and
// Admins). lazyCard comes from admin-characters.js.

const pointsKinds = { stipend: 'Daily points', draw: 'Daily draw', grant: 'Grant', purchase: 'Shop order', starting: 'Starting points',
  checkin: 'Daily check-in', 'checkin-reset': 'Check-in reset' };

function pointsWhat(e) {
  const kind = pointsKinds[e.kind] || e.kind;
  if (e.kind === 'stipend') return `${kind} (${plural(Number(e.note) || 1, 'day')})`;
  if (e.kind === 'checkin') return `${kind}: ${checkInKinds[e.note] || e.note}`;
  return e.note ? `${kind}: ${e.note}` : kind;
}

function pointsLedger(ledger, withActor) {
  if (!ledger.length) return body(h('p', { class: 'hint' }, 'No changes yet.'));
  return table([
    { label: 'When', value: e => stamp(e.time) },
    { label: 'Change', num: true, value: e => (e.delta > 0 ? '+' : '') + num(e.delta) },
    { label: 'Balance', num: true, opt: true, value: e => num(e.balance) },
    { label: 'What', grow: true, value: pointsWhat },
    withActor && { label: 'By', opt: true, value: e => e.actor ? mono(e.actor) : h('span', { class: 'muted' }, '-') },
  ].filter(Boolean), ledger, { short: true });
}

function pointsFacts(wallet) {
  const draw = wallet.enabled && wallet.drawAverage > 0;
  return body(facts([
    ['Balance', h('b', { class: 'num' }, num(wallet.balance))],
    draw ? ['Daily draw', `${num(wallet.drawAverage)} on average`]
      : ['Daily points', wallet.enabled ? num(wallet.dailyStipend) : h('span', { class: 'muted' }, 'Off')]]),
  h('p', { class: 'hint' }, !wallet.enabled ? 'The game shop does not take Kafra Points on this server now.'
    : draw ? 'Spent in the game shop: an item costs its listed price in points. Each day (from 05:00) the first login draws points once.'
      : 'Spent in the game shop: an item costs its listed price in points. Daily points arrive every day at 05:00.'));
}

registerAccountPage({ id: 'points', label: 'Kafra Points', icon: 'coins', path: '/account/points', pattern: /^\/account\/points$/, page: pointsPage, order: 20 });

accountTiles.push([10, () => lazyTile(async () => {
  const wallet = await api('GET', '/api/account/points');
  return kpi('Kafra Points', 'coins', num(wallet.balance), 'points',
    wallet.enabled ? link('/shop', null, 'Spend them in the Kafra Shop') : 'The game shop does not take them now');
})]);

accountCards.push(() => lazyCard('Latest points', link('/account/points', { class: 'more' }, 'All', icon('arrow')), async () =>
  pointsLedger((await api('GET', '/api/account/points')).ledger.slice(0, 5), false)));

async function pointsPage() {
  const wallet = await api('GET', '/api/account/points');
  return accountLayout('points', accountHead('Kafra Points', {
    actions: [densityToggle(), link('/shop', { class: 'btn secondary sm' }, icon('gift'), 'Kafra Shop')] }),
  h('div', { class: 'grid' },
    h('div', { class: 'span-4' }, card('Balance', null, pointsFacts(wallet))),
    h('div', { class: 'span-8' }, card('Latest changes', null, pointsLedger(wallet.ledger, false)))));
}

function pointsGrantForm(account) {
  return form([
    field('Points (negative takes them back)', 'amount', 'number', { step: '1', min: '-100000000', max: '100000000' }),
    h('div', { class: 'field' }, h('label', { class: 'label', for: 'f-points-note' }, 'Note (optional)'),
      h('input', { class: 'input', id: 'f-points-note', name: 'note', maxlength: '200' }))],
  'Grant points', async values => {
    const amount = Number(values.amount);
    if (!Number.isInteger(amount) || amount === 0) throw new Error('Give a whole number of points, not 0.');
    const wallet = await api('POST', `/api/admin/accounts/${encodeURIComponent(account.name)}/points`, { amount, note: values.note });
    toast(`Done. The balance is ${num(wallet.balance)}.`);
    route();
  }, 'secondary');
}

adminAccountCards.push(account => lazyCard('Kafra Points', null, async () => {
  const wallet = await api('GET', `/api/admin/accounts/${encodeURIComponent(account.name)}/points`);
  return h('div', null, pointsFacts(wallet),
    mayUse('gm') && body(h('p', { class: 'hint' }, 'Recorded in the audit log and the account\'s ledger.'), pointsGrantForm(account)),
    pointsLedger(wallet.ledger, true));
}));
