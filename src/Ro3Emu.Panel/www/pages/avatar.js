// Custom avatars (docs/systems/custom-avatars.md, a fork addition): an account keeps up to three pictures it uploads
// (cropped here to the client's 128x128 head), each with a name of its own (/account/avatar). Characters choose what they wear
// in the game's avatar list, which also holds the monster heads they earned (the owner, 2026-12-22: the panel only
// manages the pictures). Nobody reviews an upload: it shows at once, and replacing a picture changes it for every
// character wearing it. Staff see what is worn, take a picture down and give a character nobody
// plays an NPC's head (/admin/avatars).
// busy() and confirmBox() come from admin-tools.js, thumb() from database.js.
'use strict';

registerAccountPage({ id: 'avatar', label: 'Custom avatars', icon: 'user', path: '/account/avatar', pattern: /^\/account\/avatar$/, page: avatarPage, order: 30 });
// the page's first address, which older links still open
routes.push([/^\/avatar$/, () => { navigate('/account/avatar', true); return null; }, 'account']);
registerAdminPage({ id: 'avatars', label: 'Custom avatars', icon: 'user', path: '/admin/avatars', pattern: /^\/admin\/avatars$/, page: adminAvatarsPage, role: 'moderator' });
accountTiles.push([40, () => lazyTile(async () => {
  const page = await api('GET', '/api/account/avatar');
  return kpi('Custom avatars', 'user', num(page.slots.filter(s => s.picture).length), `/ ${num(page.slots.length)}`,
    link('/account/avatar', null, 'Worn through the avatar list in the game'));
})]);

/** The game's head size (AvatarProtocol.Size): what an upload is cropped to. */
const avatarSize = 128;
/** The largest picture file the page opens; the crop is far smaller. */
const avatarFileLimit = 20 << 20;

const avatarSrc = (picture, staff) => (staff ? '/api/admin/avatars/picture/' : '/api/account/avatar/picture/') + picture;
const avatarImage = (picture, staff) => h('img', { class: 'avatar-face', src: avatarSrc(picture, staff), alt: '', decoding: 'async' });
const avatarEmpty = () => h('span', { class: 'avatar-face empty', 'aria-hidden': 'true' }, icon('user'));

/** What a character wears: its picture, a monster's (or NPC's) head, or nothing. */
function avatarFace(picture, src, name, staff) {
  if (picture) return avatarImage(picture, staff);
  return name ? thumb(src, name, 'avatar-face') : avatarEmpty();
}

/** Asks for a picture, then lets the player move and zoom it in a 128x128 square; resolves the square as base64 PNG. */
function avatarCropper(file, host) {
  return new Promise((resolve, reject) => {
    if (!file.type.startsWith('image/') || file.size > avatarFileLimit) { reject(new Error('Choose a picture file of at most 20 MB.')); return; }
    const reader = new FileReader();
    reader.onerror = () => reject(new Error('The picture could not be read.'));
    reader.onload = () => {
      const img = new Image();
      img.onerror = () => reject(new Error('The picture could not be read.'));
      img.onload = () => avatarCrop(img, host, resolve);
      img.src = reader.result; // a data: address: the panel's pictures come from itself or data: only
    };
    reader.readAsDataURL(file);
  });
}

/** The crop square: drag moves the picture, the slider zooms; Save resolves the square, Cancel null. */
function avatarCrop(img, host, resolve) {
  const canvas = h('canvas', { class: 'avatar-canvas', width: avatarSize, height: avatarSize, 'aria-label': 'Drag to move the picture' });
  const zoom = h('input', { type: 'range', class: 'avatar-zoom', min: '1', max: '4', step: '0.01', value: '1', 'aria-label': 'Zoom' });
  const base = Math.max(avatarSize / img.naturalWidth, avatarSize / img.naturalHeight);
  let scale = base, left = (avatarSize - img.naturalWidth * base) / 2, top = (avatarSize - img.naturalHeight * base) / 2;
  const draw = () => {
    left = Math.min(0, Math.max(avatarSize - img.naturalWidth * scale, left));
    top = Math.min(0, Math.max(avatarSize - img.naturalHeight * scale, top));
    const g = canvas.getContext('2d');
    g.clearRect(0, 0, avatarSize, avatarSize);
    g.imageSmoothingQuality = 'high';
    g.drawImage(img, left, top, img.naturalWidth * scale, img.naturalHeight * scale);
  };
  zoom.addEventListener('input', () => {
    const next = base * Number(zoom.value), middle = avatarSize / 2;
    left = middle - (middle - left) * next / scale;
    top = middle - (middle - top) * next / scale;
    scale = next;
    draw();
  });
  avatarDrag(canvas, (dx, dy) => { left += dx; top += dy; draw(); });
  const done = value => { host.replaceChildren(); resolve(value); };
  host.replaceChildren(h('div', { class: 'avatar-cropper' }, canvas,
    h('div', { class: 'avatar-crop-side' }, h('label', { class: 'label' }, 'Zoom', zoom),
      h('p', { class: 'hint' }, 'Drag the picture to place it in the square.'),
      h('div', { class: 'row' },
        h('button', { type: 'button', class: 'btn accent sm', onclick: () => done(canvas.toDataURL('image/png').split(',')[1]) }, 'Use this picture'),
        h('button', { type: 'button', class: 'btn secondary sm', onclick: () => done(null) }, 'Cancel')))));
  draw();
}

/** Calls move(dx, dy) in canvas pixels while a pointer drags over the canvas. */
function avatarDrag(canvas, move) {
  let last = null;
  canvas.addEventListener('pointerdown', e => { last = [e.clientX, e.clientY]; canvas.setPointerCapture(e.pointerId); });
  canvas.addEventListener('pointermove', e => {
    if (!last) return;
    const ratio = avatarSize / canvas.clientWidth;
    move((e.clientX - last[0]) * ratio, (e.clientY - last[1]) * ratio);
    last = [e.clientX, e.clientY];
  });
  for (const end of ['pointerup', 'pointercancel']) canvas.addEventListener(end, () => { last = null; });
}

/** A slot's name: the player's, or the one the game shows for it. */
const avatarSlotName = s => s.name || `Custom avatar ${s.slot}`;

/** Posts to the avatar API from a button, shows the page it answers with, and puts a refusal in the ask area. */
function avatarPoster(ask, show) {
  const fail = e => ask.replaceChildren(h('p', { class: 'form-error', role: 'alert' }, e.message));
  const post = async (button, path, payload, done) => {
    try { show(await busy(button, () => api('POST', path, payload))); toast(done); }
    catch (e) { fail(e); }
  };
  return { fail, post };
}

/** The account's three picture slots, each uploaded, replaced, renamed or emptied here. */
function avatarSlots(page, show) {
  const ask = h('div', { class: 'avatar-ask' });
  const io = avatarPoster(ask, show);
  return card('Your pictures', null, body(ask, h('div', { class: 'avatar-slots' }, page.slots.map(s => avatarSlot(page, s, ask, io)))));
}

/** One slot: its picture or an empty square, its name, and its actions. */
function avatarSlot(page, s, ask, io) {
  const label = () => h('b', s.name ? { translate: 'no' } : null, avatarSlotName(s));
  const name = h('div', { class: 'avatar-slot-name' }, label());
  const actions = h('div', { class: 'row' }, avatarUpload(page, s, ask, io));
  if (s.picture) {
    const rename = h('button', { type: 'button', class: 'btn secondary sm' }, 'Rename');
    rename.addEventListener('click', () => name.replaceChildren(avatarRename(s, io, () => name.replaceChildren(label()))));
    const remove = h('button', { type: 'button', class: 'btn danger sm' }, h('i', { class: 'spin' }), 'Delete');
    remove.addEventListener('click', async () => {
      if (await confirmBox(ask, 'Delete this picture? Characters wearing it go back to their own heads.', 'Delete'))
        await io.post(remove, '/api/account/avatar/delete', { slot: s.slot }, 'Deleted.');
    });
    actions.append(rename, remove);
  }
  return h('div', { class: 'avatar-slot' }, s.picture ? avatarImage(s.picture) : avatarEmpty(), name, actions);
}

/** Upload (or replace): the file, then the crop square in the ask area, then the slot holds the square. */
function avatarUpload(page, s, ask, io) {
  const file = h('input', { type: 'file', accept: 'image/*', hidden: true });
  const upload = h('button', { type: 'button', class: 'btn secondary sm', disabled: page.uploadsLeft <= 0 },
    h('i', { class: 'spin' }), icon('pen'), s.picture ? 'Replace' : 'Upload');
  upload.addEventListener('click', () => file.click());
  file.addEventListener('change', async () => {
    const chosen = file.files[0];
    file.value = '';
    if (!chosen) return;
    try {
      const png = await avatarCropper(chosen, ask);
      if (png) await io.post(upload, '/api/account/avatar/upload', { slot: s.slot, png },
        s.picture ? 'Replaced. Every character wearing it shows the new picture.' : 'Uploaded. Characters can wear it now.');
    } catch (e) { io.fail(e); }
  });
  return [upload, file];
}

/** The name field that stands in for a slot's name while it is renamed; empty gives the default name back. */
function avatarRename(s, io, cancel) {
  const input = h('input', { class: 'input', type: 'text', maxlength: '12', value: s.name, placeholder: `Custom avatar ${s.slot}`, 'aria-label': 'Name' });
  const save = h('button', { type: 'button', class: 'btn accent sm' }, h('i', { class: 'spin' }), 'Save');
  save.addEventListener('click', () => io.post(save, '/api/account/avatar/rename', { slot: s.slot, name: input.value.trim() }, 'Saved.'));
  input.addEventListener('keydown', e => { if (e.key === 'Enter') save.click(); else if (e.key === 'Escape') cancel(); });
  queueMicrotask(() => input.focus());
  return h('div', { class: 'avatar-rename' }, input, save, h('button', { type: 'button', class: 'btn secondary sm', onclick: cancel }, 'Cancel'));
}

/** The rules beside the pictures: uploads left today and the kills a monster head needs. */
function avatarRules(page) {
  return card('How it works', null, body(
    facts([['Uploads left today', h('span', { class: 'num' }, `${num(page.uploadsLeft)} / ${num(page.uploadsPerDay)}`)],
      ['Monster heads', h('span', { class: 'num' }, `${num(page.monsterKills)} kills`)]]),
    h('p', { class: 'hint' }, 'In the game, each picture is a head of its own in the avatar list, after the heads you already have, and the monster heads come last. Choose what to wear there.'),
    h('p', { class: 'hint' }, 'Other players see it once their game is up to date: the launcher updates it.'),
    h('p', { class: 'hint' }, 'Upload only pictures you may share: everyone on the server sees them, they are also shown on this website, and staff can take one down.')));
}

async function avatarPage() {
  const host = h('div', { class: 'grid' });
  const show = page => host.replaceChildren(
    h('div', { class: 'span-8 stack' }, avatarSlots(page, show)),
    h('div', { class: 'span-4 stack' }, avatarRules(page)));
  show(await api('GET', '/api/account/avatar'));
  return accountLayout('avatar', accountHead('Custom avatars',
    { subtitle: 'Upload pictures here; each character wears one, or a monster head it earned, through the avatar list in the game.' }), host);
}

// ---------------------------------------------------------------- staff

/** The staff table's row actions: take a picture down (it leaves every slot holding it, and every character wearing it
 *  goes back to its own head). */
function avatarTakeDown(row, ask) {
  if (!row.picture) return null;
  const button = h('button', { type: 'button', class: 'btn danger sm' }, h('i', { class: 'spin' }), 'Take down');
  button.addEventListener('click', async () => {
    if (!await confirmBox(ask, 'Take this picture down? Every character wearing it goes back to its own head.', 'Take down')) return;
    try {
      const done = await busy(button, () => api('POST', '/api/admin/avatars/take-down', { picture: row.picture }));
      toast(`Taken down. Characters that wore it: ${num(done.characters)}.`);
      route();
    } catch (e) { ask.replaceChildren(h('p', { class: 'form-error', role: 'alert' }, e.message)); }
  });
  return button;
}

/** GM: give a character (by name) an NPC's head; NPC 0 takes it off. */
function avatarStaffForm() {
  return form([field('Character', 'character', 'text', { maxlength: '32' }), field('NPC id (0 takes it off)', 'npc', 'number', { min: '0' })],
    'Set the head', async values => {
      await api('POST', '/api/admin/avatars/staff', { character: values.character, npc: Number(values.npc) });
      toast('Saved.');
      route();
    }, 'secondary');
}

async function adminAvatarsPage() {
  requireRole('moderator');
  const { worn } = await api('GET', '/api/admin/avatars');
  const ask = h('div', { class: 'confirm-slot' });
  const rows = worn.length ? table([
    { label: 'Head', value: r => avatarFace(r.picture, r.npcIcon, r.npc && r.npcName, true) },
    { label: 'Character', grow: true, value: r => link('/characters/' + r.character, { class: 'row-link', translate: 'no' }, r.name || ('#' + r.character)) },
    { label: 'Kind', value: r => r.picture ? chip('info', 'Uploaded picture') : chip('plain', 'Monster or NPC') },
    { label: 'Monster or NPC', opt: true, value: r => r.npcName || '' },
    { label: '', value: r => avatarTakeDown(r, ask) },
  ], worn) : emptyState('user', 'Nobody wears a custom avatar', 'Players choose one on their account page.');
  return adminLayout('avatars', pageHead({ crumbs: adminCrumbs({ label: 'Custom avatars' }), title: 'Custom avatars',
    subtitle: 'Every character that wears a custom avatar. Uploads are not reviewed: take down a picture that should not be shown.' }),
  card('Worn now', null, [ask, rows]),
  mayUse('gm') && card('Staff head', null, body(h('p', { class: 'hint' }, 'For a character nobody plays (the Kafra assistant): it wears the NPC\'s head.'), avatarStaffForm())));
}
