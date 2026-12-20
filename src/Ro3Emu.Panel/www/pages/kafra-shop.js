// The Kafra shop (/shop, docs/systems/kafra-points.md): the player spends their account's Kafra Points on one of the
// realm's packs or a package of the game's top-up panel, at its price there, and the server mails the goods to the
// character they choose. Each order carries an id the page makes up when the player confirms, so the same request sent
// again buys once.
// busy() comes from admin-tools.js, thumb() from database.js.
'use strict';

routes.push([/^\/shop$/, shopPage, 'shop']);
titles.shop = 'Kafra Shop';

/** A fresh order id: 32 hex digits (KafraShopService takes 8 to 64 letters, digits or dashes). */
const shopOrderId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');

/** The goods as one line: "300 Sacred Crystal + 30 Sacred Crystal". */
const shopGoodsText = goods => goods.map(g => `${num(g.count)} ${g.name}`).join(' + ');

/** Asks in the page before an order is placed; resolves true to buy. */
function shopConfirm(host, message) {
  return new Promise(resolve => {
    const done = answer => { box.remove(); resolve(answer); };
    const box = h('div', { class: 'confirm calm', role: 'alertdialog', 'aria-live': 'assertive' }, h('p', null, icon('gift'), message),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn accent sm', onclick: () => done(true) }, 'Buy'),
        h('button', { type: 'button', class: 'btn secondary sm', onclick: () => done(false) }, 'Cancel')));
    host.replaceChildren(box);
    box.querySelector('button').focus();
    box.scrollIntoView({ block: 'nearest' });
  });
}

/** The tile's price and its button, which says when the points fall short. */
function shopBuy(offer, balance, onbuy) {
  const short = balance < offer.points;
  const button = h('button', { type: 'button', class: 'btn accent sm', disabled: short }, h('i', { class: 'spin' }), short ? 'Not enough points' : 'Buy');
  button.addEventListener('click', () => onbuy(offer, button));
  return [h('span', { class: 'shop-price num' }, `${num(offer.points)} points`), button];
}

/** One package: its main goods large, the bonus under it, the price and the button. */
function shopTile(offer, balance, onbuy) {
  const [main, ...bonus] = offer.goods;
  return h('div', { class: 'card shop-tile' + (balance < offer.points ? ' short' : '') },
    thumb(main.icon, main.name, 'q5', 'xl'),
    h('b', { class: 'shop-amount num' }, num(main.count)),
    h('span', { class: 'shop-name', translate: 'no' }, main.name),
    bonus.map(g => h('span', { class: 'shop-bonus' }, 'Bonus', ' ', h('span', { class: 'num', translate: 'no' }, `+${num(g.count)} ${g.name}`))),
    shopBuy(offer, balance, onbuy));
}

/** One pack: its name and discount, each of its goods, what they are worth struck through, the price and the button. */
function shopPackTile(offer, balance, onbuy) {
  const off = offer.worth > offer.points ? Math.round(100 - offer.points * 100 / offer.worth) : 0;
  return h('div', { class: 'card shop-tile shop-pack' + (balance < offer.points ? ' short' : '') },
    off > 0 && h('span', { class: 'shop-off num', translate: 'no' }, `-${off}%`),
    h('b', { class: 'shop-pack-name', translate: 'no' }, offer.name),
    h('ul', { class: 'shop-goods' }, offer.goods.map(g => h('li', null, thumb(g.icon, g.name, 'q5'),
      h('span', { class: 'shop-name', translate: 'no' }, g.name), h('b', { class: 'num' }, `×${num(g.count)}`)))),
    offer.worth > 0 && h('s', { class: 'shop-worth num' }, `Worth ${num(offer.worth)} points`),
    shopBuy(offer, balance, onbuy));
}

/** The character the mail goes to, last played first. */
function shopPicker(characters) {
  return h('div', { class: 'field' }, h('label', { class: 'label', for: 'f-shop-character' }, 'Mail to'),
    h('select', { class: 'input', id: 'f-shop-character', translate: 'no' },
      characters.map(c => h('option', { value: String(c.id) }, c.name))));
}

async function shopPage() {
  const shop = await api('GET', '/api/account/shop');
  const ask = h('div', { class: 'shop-ask' });
  const picker = shop.characters.length ? shopPicker(shop.characters) : null;
  async function buy(offer, button) {
    const id = Number(picker.querySelector('select').value);
    const character = shop.characters.find(c => c.id === id);
    const what = offer.name || shopGoodsText(offer.goods);
    if (!character || !await shopConfirm(ask, `Buy ${what} for ${num(offer.points)} Kafra Points? The mail goes to ${character.name}.`)) return;
    const order = shopOrderId();
    try {
      const done = await busy(button, () => api('POST', '/api/account/shop', { offer: offer.id, character: character.id, order }));
      toast(`Mailed to ${done.character}. ${num(done.balance)} points left.`);
      route();
    } catch (e) { ask.replaceChildren(h('p', { class: 'form-error', role: 'alert' }, e.message)); }
  }
  const tiles = (offers, tile) => h('div', { class: 'shop-tiles' }, offers.map(o => tile(o, shop.balance, buy)));
  const packs = shop.offers.filter(o => o.name);
  const cards = !shop.open ? [card('Packages', null, body(emptyState('coins', 'The shop is closed', 'Purchases do not take Kafra Points on this server now.')))]
    : !picker ? [card('Packages', null, body(emptyState('user', 'No characters yet', 'Create one in the game first: what you buy is mailed to a character.')))]
      : [packs.length > 0 && card('Special packs', null, body(ask, tiles(packs, shopPackTile))),
        card('Packages', null, body(packs.length > 0 ? null : ask, tiles(shop.offers.filter(o => !o.name), shopTile)))];
  return [pageHead({ crumbs: [{ href: '/', label: 'Home' }, { label: 'Kafra Shop' }], title: 'Kafra Shop',
    subtitle: 'Spend Kafra Points on special packs and on the game\'s top-up packages, at their in-game prices. What you buy arrives by mail in the game.' }),
  h('div', { class: 'grid' },
    h('div', { class: 'span-8 stack' }, cards),
    h('div', { class: 'span-4 stack' }, card('Your order', null, body(
      facts([['Kafra Points', h('b', { class: 'num' }, num(shop.balance))]]),
      picker,
      h('p', { class: 'hint' }, 'The mail never expires: claim it in the game\'s mailbox. The first-purchase bonus stays with the in-game top-up.'),
      link('/account', { class: 'btn secondary sm' }, icon('list'), 'Points history')))))];
}
