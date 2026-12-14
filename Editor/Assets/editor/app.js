/* MapExpansions editor docks. The mod holds all editor state; the page asks for it once and then re-renders on
 * `editor.changed`, which the mod pushes at most ten times a second and only when something changed. What only
 * the page cares about (open groups, the filter, the left tab, the log pane) lives in `ui` below. */

const ui = {
  tab: 'scene',
  leftOpen: true,
  logOpen: false,
  filter: '',
  open: { copies: true, rules: false, boxes: true, points: true },
  pointMenu: false,
  // The open snap step list: which one and where its button stood, or null.
  menu: null,
  editing: false,
  last: null,
};

// The tree is rebuilt on every change, so a long unfiltered group shows its head only.
const MAX_ROWS = 120;

const el = (tag, cls, text) => {
  const node = document.createElement(tag);
  if (cls) node.className = cls;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
};

const icon = (name, cls) => {
  const img = el('img', cls ? 'ico ' + cls : 'ico');
  img.src = 'i-' + name + '.png';
  return img;
};

function parse(raw) {
  if (!raw) return null;
  try { return JSON.parse(raw); } catch (e) { console.error('unreadable editor state:', e.message); return null; }
}

const call = (name, arg) => render(parse(s1.call(name, arg === undefined ? '' : String(arg))));

const commaDecimals = () => typeof navigator !== 'undefined'
  && ['de', 'fr', 'es', 'it', 'pt'].indexOf(String(navigator.language).slice(0, 2)) >= 0;
const decimal = (s) => commaDecimals() ? String(s).replace('.', ',') : String(s);
const num = (v, digits) => decimal(Number(v).toFixed(digits));
const size = (v) => v ? v.map((n) => num(n, 2)).join(' × ') + ' m' : '';

/* Tooltips: the mod draws them beside the cursor. A tooltip added to the page would rebuild the whole page on
 * every hover and again when the pointer leaves, which made a sweep over the toolbar stutter. */

const hideTip = () => s1.call('editor.tip', '');

function tip(anchor, text, key) {
  anchor.addEventListener('mouseenter', () => s1.call('editor.tip', key ? text + '\t' + key : text));
  anchor.addEventListener('mouseleave', hideTip);
  anchor.addEventListener('click', hideTip);
}

/* A toolbar button: icon, optional label and value, a tooltip with the key. */
function btn(parent, o) {
  const b = el('div', 'btn' + (o.label || o.val ? '' : ' icon') + (o.cls ? ' ' + o.cls : ''));
  b.appendChild(icon(o.icon));
  if (o.label) b.appendChild(el('div', '', o.label));
  if (o.val) b.appendChild(el('div', 'val', o.val));
  if (o.badge) b.appendChild(el('div', 'badge', o.badge));
  if (o.tip) tip(b, o.tip, o.key);
  // A greyed-out button only explains itself; the tooltip names what it is waiting for.
  const off = (' ' + (o.cls || '') + ' ').indexOf(' off ') >= 0;
  b.addEventListener('click', off ? () => {} : o.click);
  parent.appendChild(b);
  return b;
}

const gridText = (v) => decimal(v) + ' m';
const turnText = (v) => v + '°';

/* The value half of a snap button: shows the step and opens the list of steps under itself. */
function stepDrop(parent, kind, text, tipText) {
  const b = el('div', 'btn drop' + (ui.menu && ui.menu.kind === kind ? ' on' : ''));
  b.appendChild(el('div', 'val', text));
  b.appendChild(icon('down'));
  tip(b, tipText);
  b.addEventListener('click', () => {
    if (ui.menu && ui.menu.kind === kind) ui.menu = null;
    else {
      const r = b.rect ? b.rect() : b.getBoundingClientRect();
      ui.menu = { kind, x: r ? r.x : 0, y: r ? r.y + r.height + 4 : 50 };
    }
    render(ui.last);
  });
  parent.appendChild(b);
}

function fill(id) {
  const box = document.getElementById(id);
  box.replaceChildren();
  return box;
}

function renderToolbar(s) {
  const file = fill('file-tools');
  btn(file, {
    icon: 'save', cls: s.dirty > 0 ? 'primary' : '', label: s.dirty > 0 ? t('Save') : '',
    badge: s.dirty > 0 ? s.dirty : '', tip: s.dirty > 0 ? t('Save {0} changes', s.dirty) : t('Everything saved'),
    key: t('Ctrl+S'), click: () => call('editor.save'),
  });
  btn(file, {
    icon: 'undo', cls: s.undo > 0 ? '' : 'off', key: t('Ctrl+Z'), click: () => call('editor.undo'),
    tip: s.nextUndo ? t('Undo: {0}', s.nextUndo) : t('Nothing to undo'),
  });
  btn(file, {
    icon: 'redo', cls: s.redo > 0 ? '' : 'off', key: t('Ctrl+Y'), click: () => call('editor.redo'),
    tip: s.nextRedo ? t('Redo: {0}', s.nextRedo) : t('Nothing to redo'),
  });

  const mode = fill('mode-tools');
  for (const [m, ic, name, key] of [['Move', 'move', t('Move'), 'W'], ['Rotate', 'rotate', t('Rotate'), 'E'], ['Scale', 'scale', t('Scale'), 'R']])
    btn(mode, { icon: ic, cls: s.mode === m ? 'on' : '', tip: name, key, click: () => call('editor.mode', m) });

  // As in Unity and Unreal: the symbol switches snapping on and off, the value beside it opens the step list.
  const snap = fill('snap-tools');
  const step = s.gridStep || 0.5;
  btn(snap, { icon: 'grid', cls: s.grid ? 'on' : '', tip: s.grid ? t('Grid on, {0}', gridText(step)) : t('Grid off'), click: () => call('editor.snap', 'grid') });
  stepDrop(snap, 'grid', gridText(step), t('Choose grid step'));
  const turn = s.turnStep || 15;
  btn(snap, { icon: 'turn', cls: s.turn ? 'on' : '', tip: s.turn ? t('Rotation step on, {0}', turnText(turn)) : t('Rotation step off'), click: () => call('editor.snap', 'turn') });
  stepDrop(snap, 'turn', turnText(turn), t('Choose rotation step'));
  btn(snap, { icon: 'edges', cls: s.edges ? 'on' : '', tip: t('Snap to edges of other objects'), click: () => call('editor.snap', 'edges') });

  // Each tool waits for a click into the view; the button again or Esc ends it.
  const add = fill('add-tools');
  const hollow = !!(s.area && s.area.effect === 'Hollow');
  const tool = (name, icon, label, tipText, off, offTip) => btn(add, {
    icon, label, cls: s.pickTool === name ? 'on' : off ? 'off' : '', key: s.pickTool === name ? 'Esc' : '',
    tip: off ? offTip : tipText, click: () => call('editor.pick', name),
  });
  tool('Remove', 'rule', t('Remove'), t('Rule that removes the clicked object'));
  tool('Block', 'block', t('Blocker'), t('Invisible wall on the clicked surface'));
  tool('Panel', 'panel', t('Panel'), t('Visible plate on the clicked surface'));
  tool('Opening', 'opening', t('Opening'), t('Passage into the clicked wall'), !hollow, t('Needs a selected hollow rule'));
  btn(add, {
    icon: 'apply', label: t('Apply'), badge: s.pending > 0 ? s.pending : '', cls: s.pending > 0 ? 'primary' : 'off',
    tip: s.pending > 0 ? t('Rebuild {0} rules', s.pending) : t('No rule is waiting'), click: () => call('editor.apply'),
  });

  const end = fill('end-tools');
  btn(end, { icon: 'top', cls: s.top ? 'on' : '', tip: t('Top view'), key: 'T', click: () => call('editor.top') });
  btn(end, { icon: 'help', cls: s.help ? 'on' : '', tip: t('All keys'), key: 'F1', click: () => call('editor.help') });
  btn(end, { icon: 'play', label: t('Play'), tip: t('Play from the camera'), key: 'Tab', click: () => s1.call('editor.play', '') });
  btn(end, { icon: 'close', tip: t('Close editor'), key: 'F4', click: () => s1.call('editor.close', '') });
}

/* Left dock: scene tree and catalog */

/* The names in these tables are keys: they go through t() where they are shown. */
const effects = {
  Hide: ['hide', 'Hide'], Remove: ['remove', 'Remove'], NoCollision: ['nocollision', 'No collision'],
  Hollow: ['hollow', 'Hollow out'], Cut: ['cut', 'Cut'],
};
const pointKinds = {
  locations: ['location', 'Location'], dealLocations: ['deal', 'Deal location'], parkingLots: ['parking', 'Parking lot'],
  buildings: ['building', 'Building'], regions: ['region', 'Region'], shops: ['shop', 'Shop'],
};
const copyIcon = (c) => c.kind === 'model' ? 'model' : c.kind === 'prefab' ? 'prefab' : 'copy-kind';

function renderTabs(s) {
  const tabs = fill('left-tabs');
  const total = s.copies.length + (s.rules || []).length + (s.boxes || []).length + (s.points || []).length;
  for (const [id, ic, name, count] of [['scene', 'source', t('Scene'), total], ['catalog', 'prefab', t('Catalog'), '']]) {
    const tab = el('div', ui.tab === id ? 'tab active' : 'tab');
    tab.appendChild(icon(ic));
    tab.appendChild(el('div', '', name));
    if (count !== '') tab.appendChild(el('div', 'count', count));
    tab.addEventListener('click', () => { ui.tab = id; render(ui.last); });
    tabs.appendChild(tab);
  }
  tabs.appendChild(el('div', 'spacer'));
  btn(tabs, { icon: 'collapse', tip: t('Collapse sidebar'), click: () => { ui.leftOpen = false; render(ui.last); } });
  document.getElementById('scene').className = ui.tab === 'scene' ? 'pane' : 'pane hidden';
  document.getElementById('catalog').className = ui.tab === 'catalog' ? 'pane' : 'pane hidden';

  const left = document.getElementById('left');
  const rail = document.getElementById('left-collapsed');
  left.className = ui.leftOpen ? 'side dock' : 'side dock hidden';
  rail.className = ui.leftOpen ? 'collapsed dock hidden' : 'collapsed dock';
  rail.replaceChildren();
  btn(rail, { icon: 'expand', tip: t('Expand sidebar'), click: () => { ui.leftOpen = true; render(ui.last); } });
  btn(rail, { icon: 'source', tip: t('Scene'), click: () => { ui.leftOpen = true; ui.tab = 'scene'; render(ui.last); } });
  btn(rail, { icon: 'prefab', tip: t('Catalog'), click: () => { ui.leftOpen = true; ui.tab = 'catalog'; render(ui.last); } });
}

function groupHead(tree, id, name, count, extra) {
  const filtering = ui.filter.length > 0;
  const open = filtering || ui.open[id];
  const h = el('div', 'ghead');
  h.appendChild(icon(open ? 'down' : 'right', 'small muted'));
  h.appendChild(el('div', 'title', name));
  h.appendChild(el('div', 'count', count));
  h.appendChild(el('div', 'spacer'));
  if (extra) extra(h);
  h.addEventListener('click', () => { ui.open[id] = !ui.open[id]; render(ui.last); });
  tree.appendChild(h);
  return open;
}

function item(tree, o) {
  const r = el('div', 'item' + (o.selected ? ' selected' : '') + (o.deep ? ' deep' : ''));
  r.appendChild(icon(o.icon, 'small'));
  if (o.sub) {
    const l = el('div', 'label');
    l.appendChild(el('div', 'name', o.name));
    l.appendChild(el('div', 'sub', o.sub));
    r.appendChild(l);
  } else {
    r.appendChild(el('div', 'name', o.name));
  }
  if (o.tag) r.appendChild(el('div', o.warn ? 'tag warn' : 'tag', o.tag));
  if (o.dirty) r.appendChild(el('div', 'dot'));
  r.addEventListener('click', o.click);
  tree.appendChild(r);
}

const matches = (text) => !ui.filter || String(text).toLowerCase().indexOf(ui.filter) >= 0;

const cmp = (a, b) => (a < b ? -1 : a > b ? 1 : 0);

// The expansion's own layer first, then the shops and other layers by name.
function byGroupThenName(a, b) {
  return cmp(a.expansion, b.expansion)
    || (a.owner === 'expansion' ? 0 : 1) - (b.owner === 'expansion' ? 0 : 1)
    || cmp(a.owner, b.owner)
    || cmp(a.id.toLowerCase(), b.id.toLowerCase());
}

const sideName = (side) => (side === 'Main' ? t('Main world') : t('Expansion'));

/* Where a rule looks: the parent it needs, and whether a box limits it. */
function ruleWhere(r) {
  const parts = [];
  if (r.parent) parts.push(t('in {0}', r.parent));
  if (r.bounded) parts.push(t('with area'));
  return parts.join(', ');
}

function capped(tree, list, each) {
  const shown = ui.filter ? list : list.slice(0, MAX_ROWS);
  shown.forEach(each);
  if (shown.length < list.length) tree.appendChild(el('div', 'sub-head', t('{0} more, use the filter', list.length - shown.length)));
}

function renderTree(s) {
  const tree = fill('tree');
  const selected = new Set(s.keys || []);
  const areaKey = s.area ? s.area.key : null;
  const pointEntry = s.point ? s.point.entry : null;

  // The mod lists a copy last once it is rebuilt, so an edit would make it jump; group and name keep rows still.
  const copies = s.copies.filter((c) => matches(c.id) || matches(c.owner)).sort(byGroupThenName);
  if (groupHead(tree, 'copies', t('Objects'), copies.length)) {
    let owner = null;
    capped(tree, copies, (c) => {
      const g = c.expansion + ' / ' + c.owner;
      if (g !== owner) { owner = g; tree.appendChild(el('div', 'sub-head', g)); }
      item(tree, { icon: copyIcon(c), name: c.id, selected: selected.has(c.key), dirty: c.dirty, click: () => call('editor.select', c.key) });
    });
  }

  const ruleOrder = new Map((s.rules || []).map((r, i) => [r, i]));
  const ruleText = (r) => [r.id, r.name, r.parent, t((effects[r.effect] || ['', r.effect])[1])].join(' ');
  const rules = (s.rules || []).filter((r) => matches(ruleText(r))).sort((a, b) =>
    cmp(a.expansion, b.expansion) || cmp(a.side, b.side) || ruleOrder.get(a) - ruleOrder.get(b));
  if (groupHead(tree, 'rules', t('Rules'), rules.length)) {
    let group = null;
    capped(tree, rules, (r) => {
      const g = r.expansion + ' / ' + sideName(r.side);
      if (g !== group) { group = g; tree.appendChild(el('div', 'sub-head', g)); }
      const e = effects[r.effect] || ['rule', r.effect];
      item(tree, {
        icon: e[0], name: r.name || r.id, sub: ruleWhere(r), selected: r.key === areaKey,
        tag: r.pending ? t('waiting') : r.stale ? t('reload') : '', warn: r.pending || r.stale,
        click: () => call('editor.area', r.key),
      });
      for (let i = 0; i < r.openings; i++) {
        const k = r.key + '/opening/' + i;
        item(tree, { icon: 'opening', name: t('Opening {0}', i + 1), deep: true, selected: k === areaKey, click: () => call('editor.area', k) });
      }
    });
  }

  const boxes = (s.boxes || []).filter((b) => matches(b.id) || matches(b.copy));
  if (groupHead(tree, 'boxes', t('Boxes'), boxes.length)) {
    capped(tree, boxes, (b) => item(tree, {
      icon: b.kind === 'Block' ? 'block' : 'panel', name: b.copy + ' / ' + b.id, selected: b.key === areaKey,
      click: () => call('editor.area', b.key),
    }));
  }

  const points = (s.points || []).filter((p) => matches(p.id) || matches(p.label));
  const open = groupHead(tree, 'points', t('Points'), points.length, (h) => {
    const plus = btn(h, { icon: 'plus', cls: 'add' + (ui.pointMenu ? ' on' : ''), tip: t('Add point'), click: () => {} });
    plus.addEventListener('click', (e) => { e.stopPropagation(); ui.pointMenu = !ui.pointMenu; ui.open.points = true; render(ui.last); });
  });
  if (open) {
    if (ui.pointMenu) {
      const kinds = el('div', 'kinds');
      for (const k of ['locations', 'dealLocations', 'parkingLots', 'buildings', 'regions']) {
        const c = el('div', 'chip');
        c.appendChild(icon(pointKinds[k][0], 'small'));
        c.appendChild(el('div', '', t(pointKinds[k][1])));
        c.addEventListener('click', () => { ui.pointMenu = false; call('editor.point.new', k); });
        kinds.appendChild(c);
      }
      tree.appendChild(kinds);
    }
    capped(tree, points, (p) => {
      const entry = p.key.slice(0, p.key.lastIndexOf('/'));
      item(tree, {
        icon: (pointKinds[p.kind] || ['location'])[0], name: p.id, tag: p.label, selected: entry === pointEntry,
        dirty: p.layer, click: () => call('editor.point', p.key),
      });
    });
  }
}

const sources = { Main: ['main', 'Main world'], Source: ['source', 'Source scene'], Prefabs: ['prefab', 'Prefabs'], Models: ['model', 'Models'] };

function renderCatalog(s) {
  const c = s.catalog;
  if (!c) return;
  const box = fill('sources');
  for (const id of Object.keys(sources)) {
    const b = el('div', id === c.tab ? 'source active' : 'source');
    b.appendChild(icon(sources[id][0]));
    b.appendChild(el('div', '', t(sources[id][1])));
    b.addEventListener('click', () => call('editor.catalog.tab', id));
    box.appendChild(b);
  }
  const search = document.getElementById('cat-search');
  if (!ui.editing && c.query !== undefined && search.value !== c.query) search.value = c.query;
  document.getElementById('cat-hint').textContent = c.hint || t('{0} results, click to place in front of the camera', c.results.length);
  const list = fill('results');
  const ic = sources[c.tab] ? sources[c.tab][0] : 'copy-kind';
  for (const r of c.results) {
    const e = el('div', 'result');
    e.appendChild(icon(ic));
    const text = el('div', 'text');
    text.appendChild(el('div', 'name', r.label));
    if (r.detail) text.appendChild(el('div', 'detail', r.detail));
    e.appendChild(text);
    e.appendChild(icon('plus', 'small place'));
    e.addEventListener('click', () => call('editor.catalog.place', r.i));
    list.appendChild(e);
  }
}

/* Inspector */

function head(box, ic, name, kind, state) {
  const h = el('div', 'ihead');
  const tile = el('div', 'itile');
  tile.appendChild(icon(ic));
  h.appendChild(tile);
  const title = el('div', 'ititle');
  title.appendChild(el('div', 'name', name));
  title.appendChild(el('div', 'kind', kind));
  h.appendChild(title);
  if (state !== undefined) {
    const st = el('div', state ? 'state changed' : 'state');
    if (state) st.appendChild(el('div', 'dot'));
    st.appendChild(el('div', '', state ? t('unsaved') : t('saved')));
    h.appendChild(st);
  }
  box.appendChild(h);
}

function section(box, title) {
  const s = el('div', 'section');
  if (title) s.appendChild(el('div', 'stitle', title));
  box.appendChild(s);
  return s;
}

/* A number field: Enter sends `field=value` to the mod, which turns it into one undo step. */
function numField(parent, axis, axisCls, value, digits, unit, onSet) {
  const n = el('div', onSet ? 'num' : 'num readonly');
  n.appendChild(el('div', 'axis ' + axisCls, axis));
  if (!onSet) {
    n.appendChild(el('div', 'val', num(value, digits)));
    if (unit) n.appendChild(el('div', 'unit', unit));
    parent.appendChild(n);
    return;
  }
  const input = el('input', '');
  const shown = num(value, digits);
  input.value = shown;
  // Enter or leaving the field takes the typed value, as in Unity's inspector; an unreadable one stays red.
  let draft = null;
  const commit = (text) => {
    const raw = String(text).replace(',', '.').trim();
    draft = null;
    if (raw === '' || !isFinite(Number(raw))) {
      console.warn('editor: "' + raw + '" is no number; ' + axis + ' stays');
      n.className = 'num bad';
      return;
    }
    n.className = 'num';
    ui.editing = false;
    onSet(Number(raw));
  };
  input.addEventListener('input', (e) => { draft = String(e.value !== undefined ? e.value : input.value); });
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') commit(e.value !== undefined ? e.value : input.value);
  });
  input.addEventListener('blur', () => {
    if (draft !== null && draft.trim() !== shown) commit(draft);
  });
  watchFocus(input);
  n.appendChild(input);
  if (unit) n.appendChild(el('div', 'unit', unit));
  parent.appendChild(n);
}

function textField(parent, label, value, onSet) {
  const r = el('div', 'kv');
  r.appendChild(el('div', 'k', label));
  const input = el('input', 'field');
  const shown = value === undefined || value === null ? '' : String(value);
  input.value = shown;
  let draft = null;
  const commit = (text) => {
    draft = null;
    ui.editing = false;
    onSet(text);
  };
  input.addEventListener('input', (e) => { draft = String(e.value !== undefined ? e.value : input.value); });
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') commit(e.value !== undefined ? e.value : input.value);
  });
  input.addEventListener('blur', () => {
    if (draft !== null && draft !== shown) commit(draft);
  });
  watchFocus(input);
  r.appendChild(input);
  parent.appendChild(r);
}

function kv(parent, k, v) {
  if (v === undefined || v === null || v === '') return;
  const r = el('div', 'kv');
  r.appendChild(el('div', 'k', k));
  r.appendChild(el('div', 'v', v));
  parent.appendChild(r);
}

function switchRow(parent, on, main, sub, onClick, reset) {
  const r = el('div', 'switch-row');
  const label = el('div', 'label');
  label.appendChild(el('div', 'main', main));
  if (sub) label.appendChild(el('div', 'sub', sub));
  r.appendChild(label);
  if (reset) {
    const l = el('div', 'link', 'Standard');
    l.addEventListener('click', reset);
    r.appendChild(l);
  }
  const sw = el('div', on ? 'switch on' : 'switch');
  sw.appendChild(el('div', 'knob'));
  sw.addEventListener('click', onClick);
  r.appendChild(sw);
  parent.appendChild(r);
}

function actions(box, list) {
  const a = el('div', 'actions');
  for (const [ic, label, key, onClick, danger] of list) {
    const b = el('div', danger ? 'act danger' : 'act');
    b.appendChild(icon(ic, 'small'));
    b.appendChild(el('div', 'label', label));
    if (key) tip(b, label, key);
    b.addEventListener('click', onClick);
    a.appendChild(b);
  }
  box.appendChild(a);
}

function note(parent, ic, text) {
  const n = el('div', 'note');
  n.appendChild(icon(ic, 'small'));
  n.appendChild(el('div', '', text));
  parent.appendChild(n);
}

const copyActions = [
  ['frame', 'Focus', 'F', () => call('editor.frame')],
  ['drop', 'To ground', 'End', () => call('editor.drop')],
  ['duplicate', 'Duplicate', 'Ctrl+D', () => call('editor.dup')],
  ['delete', 'Delete', 'Del', () => call('editor.del'), true],
];

function renderCopy(box, s, x) {
  const n = (s.keys || []).length;
  const kind = x.kind === 'model' ? 'model' : x.kind === 'prefab' ? 'prefab' : 'copy-kind';
  const template = x.kind === 'model' ? t('Model {0}', x.template) : x.kind === 'prefab' ? 'Prefab ' + x.template : x.template;
  if (n > 1) {
    head(box, kind, t('{0} objects', n), t('Multiple selection, last {0}', x.id));
  } else {
    head(box, kind, x.id, x.expansion + ' / ' + x.owner, x.dirty);
    const pose = section(box, t('TRANSFORM'));
    const v = el('div', 'vec');
    ['x', 'y', 'z'].forEach((a, i) => numField(v, a.toUpperCase(), a, x.position[i], 2, '', (val) => call('editor.set', a + '=' + val)));
    pose.appendChild(v);
    const row = el('div', 'vec');
    numField(row, t('Rotation'), 'n', x.yaw, 1, '°', (val) => call('editor.set', 'yaw=' + val));
    numField(row, t('Size'), 'n', x.scale, 2, '×', (val) => call('editor.set', 'scale=' + val));
    pose.appendChild(row);
    kv(pose, t('Dimensions'), size(x.size));
  }
  const nav = section(box, t('NAVIGATION'));
  switchRow(nav, x.obstacle, x.obstacle ? t('NPCs walk around it') : t('NPCs walk through it'),
    x.obstacleSet ? t('Own setting') : t('Default for this kind of object'),
    () => call('editor.obstacle', x.obstacle ? 'off' : 'on'),
    x.obstacleSet ? () => call('editor.obstacle', 'default') : null);
  if (n <= 1) {
    const from = section(box, t('ORIGIN'));
    kv(from, t('Template'), template);
    kv(from, t('On'), x.onto);
    kv(from, t('Layer'), x.owner);
  }
  actions(box, copyActions.map(([ic, label, key, onClick, danger]) => [ic, t(label), key.length > 1 ? t(key) : key, onClick, danger]));
}

function renderArea(box, a) {
  if (a.effect) {
    const e = effects[a.effect] || ['rule', a.effect];
    head(box, e[0], a.name || a.label, t(e[1]) + ', ' + sideName(a.side) + (a.parent ? ', ' + t('in {0}', a.parent) : ''));
    if (a.pending || a.stale) {
      const st = section(box);
      note(st, 'warn', a.pending ? t('Waiting for Apply.') : t('Old shape until reload.'));
    }
    const w = section(box, t('EFFECT'));
    const choices = el('div', 'choices');
    for (const k of Object.keys(effects)) {
      const c = el('div', k === a.effect ? 'chip active' : 'chip');
      c.appendChild(icon(effects[k][0], 'small'));
      c.appendChild(el('div', '', t(effects[k][1])));
      c.addEventListener('click', () => call('editor.rule.effect', k));
      choices.appendChild(c);
    }
    w.appendChild(choices);
    const f = section(box, t('MATCHES'));
    textField(f, t('Name'), a.name, (v) => call('editor.rule.name', v));
    textField(f, t('Parent'), a.parent, (v) => call('editor.rule.parent', v));
    kv(f, t('ID'), a.key.slice(a.key.indexOf('/rule/') + 6));
    kv(f, t('Expansion'), a.expansion);
  } else if (a.boxKind) {
    head(box, a.boxKind === 'Block' ? 'block' : 'panel', a.label, t('{0} on {1}', a.boxKind === 'Block' ? t('Blocker') : t('Panel'), a.copy));
  } else {
    head(box, 'opening', a.label, (a.kind === 'Window' ? t('Window') : t('Opening')) + (a.ruleName ? ' ' + t('in {0}', a.ruleName) : ''));
    if (a.rule) actions(box, [['rule', t('Go to rule'), '', () => call('editor.area', a.rule)]]);
  }
  if (a.min) {
    const b = section(box, t('AREA'));
    kv(b, t('From'), a.min.map((n) => num(n, 2)).join('  '));
    kv(b, t('To'), a.max.map((n) => num(n, 2)).join('  '));
  }
  if (a.boxKind === 'Panel') {
    const m = section(box, t('MATERIAL'));
    kv(m, t('Current'), a.material || t('none'));
    textField(m, t('Search'), a.query, (v) => call('editor.materials', v));
    const mats = el('div', 'mats');
    for (const mat of a.materials || []) {
      const r = el('div', mat.name === a.material ? 'mat active' : 'mat');
      const sw = el('div', 'swatch');
      sw.style.backgroundColor = mat.color;
      r.appendChild(sw);
      r.appendChild(el('div', '', mat.name));
      r.addEventListener('click', () => call('editor.box.material', mat.name));
      mats.appendChild(r);
    }
    m.appendChild(mats);
  }
}

const pointFields = {
  dealLocations: [['name', 'Name'], ['description', 'Description'], ['region', 'Region']],
  parkingLots: [['name', 'Name']],
  buildings: [['name', 'Name']],
  shops: [['seller', 'Seller'], ['choiceText', 'Dialogue line'], ['counterReach', 'Reach']],
  regions: [['standIn', 'Stand-in']],
};
const addSubLabels = { regions: 'Add corner', parkingLots: 'Add space', buildings: 'Add door' };

function subLabel(kind, i) {
  if (kind === 'parkingLots') return i === 0 ? t('Entrance') : t('Space {0}', i);
  if (kind === 'buildings') return t('Door {0}', i + 1);
  if (kind === 'regions') return t('Corner {0}', i + 1);
  if (kind === 'shops') return t('Counter');
  return t('Point');
}

function subCount(p) {
  const f = p.fields || {};
  if (p.kind === 'regions') return (f.polygon || []).length;
  if (p.kind === 'parkingLots') return 1 + (f.spots || []).length;
  if (p.kind === 'buildings') return (f.doors || []).length;
  return 1;
}

function renderPoint(box, p) {
  const k = pointKinds[p.kind] || ['location', p.kind];
  head(box, k[0], p.label, t(k[1]) + ', ' + (p.layer ? t('changed in the layer') : t('from code')));
  const st = section(box);
  note(st, 'warn', t('Takes effect after the next load.'));

  const n = subCount(p);
  const where = section(box, n > 1 ? subLabel(p.kind, p.sub).toUpperCase() : t('TRANSFORM'));
  if (n > 1) {
    const subs = el('div', 'choices');
    for (let i = 0; i < n; i++) {
      const c = el('div', i === p.sub ? 'chip active' : 'chip', subLabel(p.kind, i));
      c.addEventListener('click', () => call('editor.point', p.entry + '/' + i));
      subs.appendChild(c);
    }
    where.appendChild(subs);
  }
  if (p.position) {
    const v = el('div', 'vec');
    ['x', 'y', 'z'].forEach((a, i) => numField(v, a.toUpperCase(), a, p.position[i], 2, '', null));
    where.appendChild(v);
    kv(where, t('Heading'), num(p.yaw, 1) + '°');
  }

  const f = p.fields || {};
  const fields = pointFields[p.kind] || [];
  if (fields.length || p.kind === 'regions') {
    const d = section(box, t('DETAILS'));
    for (const [key, label] of fields) textField(d, t(label), f[key], (v) => call('editor.point.set', key + '=' + v));
    if (p.kind === 'regions')
      switchRow(d, !!f.unlocked, f.unlocked ? t('Open from the start') : t('Has to be unlocked'), '',
        () => call('editor.point.set', 'unlocked=' + (f.unlocked ? 'false' : 'true')), null);
  }

  const list = [
    ['here', t('To view centre'), '', () => call('editor.point.here')],
    ['frame', t('Bring into view'), 'F', () => call('editor.point.frame')],
    ['walk', t('Play here'), '', () => s1.call('editor.point.play', '')],
  ];
  if (p.kind === 'regions' || p.kind === 'parkingLots' || p.kind === 'buildings') {
    list.push(['plus', t(addSubLabels[p.kind]), '', () => call('editor.point.add')]);
    list.push(['minus', t('Remove {0}', subLabel(p.kind, p.sub)), '', () => call('editor.point.remove')]);
  }
  if (p.kind !== 'shops') list.push(['delete', t('Delete'), '', () => call('editor.point.delete'), true]);
  actions(box, list);
}

// Every editor key. The first group also stands in the empty inspector; F1 shows them all.
const keyGroups = [
  ['Selection', [
    ['Click', 'select object'],
    ['Ctrl+Click', 'add to selection'],
    ['Drag', 'box around several'],
    ['W E R', 'move, rotate, scale'],
    ['F', 'bring selection into view'],
    ['Ctrl+S', 'save'],
    ['Tab', 'play and back'],
  ]],
  ['Camera', [
    ['Right mouse', 'look around, fly with WASD'],
    ['Q / E', 'down and up, while looking'],
    ['Shift', 'fly faster'],
    ['Mouse wheel', 'forward and back'],
    ['Alt+Drag', 'orbit the selection'],
    ['T', 'top view on and off'],
    ['Ctrl+1 to 9', 'store camera'],
    ['1 to 9', 'jump to stored camera'],
  ]],
  ['Edit', [
    ['Ctrl+Z', 'undo'],
    ['Ctrl+Y', 'redo'],
    ['Ctrl+D', 'duplicate'],
    ['Del', 'delete'],
    ['End', 'drop to ground'],
    ['Mouse wheel', 'rotate while placing'],
    ['Shift+Click', 'keep placing'],
    ['Esc', 'back, last closes the editor'],
    ['F1', 'all keys'],
  ]],
];

function keyList(rows) {
  const list = el('div', 'keys');
  for (const [k, what] of rows) {
    const r = el('div', 'keyrow');
    r.appendChild(el('div', 'kbd', t(k)));
    r.appendChild(el('div', 'what', t(what)));
    list.appendChild(r);
  }
  return list;
}

function renderEmpty(box) {
  const e = el('div', 'empty');
  e.appendChild(el('div', 'lead', t('Nothing selected.')));
  e.appendChild(keyList(keyGroups[0][1]));
  e.appendChild(el('div', 'more', t('F1 shows all keys.')));
  box.appendChild(e);
}

/* Overlays over the viewport: the key sheet, and the hint while placing from the catalog. */

let overlayNodes = [];
function pageRect() {
  const page = document.getElementById('editor');
  return page.rect ? page.rect() : page.getBoundingClientRect();
}

function renderOverlays(s) {
  for (const n of overlayNodes) n.remove();
  overlayNodes = [];
  const pr = pageRect();
  if (!pr || !pr.width) return;
  if (s.help) {
    const shade = el('div', 'help');
    shade.style.left = '0px';
    shade.style.top = '0px';
    shade.style.width = Math.round(pr.width) + 'px';
    shade.style.height = Math.round(pr.height) + 'px';
    // A click anywhere closes the sheet; it also keeps the click from reaching the world.
    shade.addEventListener('click', () => call('editor.help'));
    const card = el('div', 'card');
    const top = el('div', 'row head');
    top.appendChild(icon('keys'));
    top.appendChild(el('div', 'title', t('Keys')));
    top.appendChild(el('div', 'spacer'));
    top.appendChild(el('div', 'kbd', 'Esc'));
    card.appendChild(top);
    const cols = el('div', 'cols');
    for (const [name, rows] of keyGroups) {
      const col = el('div', 'col');
      col.appendChild(el('div', 'group-name', t(name).toUpperCase()));
      col.appendChild(keyList(rows));
      cols.appendChild(col);
    }
    card.appendChild(cols);
    shade.appendChild(card);
    document.body.appendChild(shade);
    overlayNodes.push(shade);
  }
  if (ui.menu) {
    const shade = el('div', 'shade');
    shade.style.left = '0px';
    shade.style.top = '0px';
    shade.style.width = Math.round(pr.width) + 'px';
    shade.style.height = Math.round(pr.height) + 'px';
    shade.addEventListener('click', () => { ui.menu = null; render(ui.last); });
    document.body.appendChild(shade);
    overlayNodes.push(shade);
    const grid = ui.menu.kind === 'grid';
    const steps = (grid ? s.gridSteps : s.turnSteps) || [];
    const now = grid ? s.gridStep : s.turnStep;
    const menu = el('div', 'menu');
    menu.style.left = Math.round(ui.menu.x) + 'px';
    menu.style.top = Math.round(ui.menu.y) + 'px';
    menu.style.width = '84px';
    for (const v of steps) {
      const o = el('div', v === now ? 'opt on' : 'opt', grid ? gridText(v) : turnText(v));
      o.addEventListener('click', () => { const kind = ui.menu.kind; ui.menu = null; call('editor.snap.step', kind + '=' + v); });
      menu.appendChild(o);
    }
    document.body.appendChild(menu);
    overlayNodes.push(menu);
  }
  if (s.picking) {
    const w = 420;
    const hint = el('div', 'placing');
    hint.style.left = Math.round(pr.width / 2 - w / 2) + 'px';
    hint.style.top = '58px';
    hint.style.width = w + 'px';
    hint.appendChild(icon({ Remove: 'rule', Block: 'block', Panel: 'panel', Opening: 'opening' }[s.pickTool] || 'rule'));
    const text = el('div', 'text');
    text.appendChild(el('div', 'name', s.picking));
    text.appendChild(el('div', 'how', t('Click places, Shift+Click keeps placing')));
    hint.appendChild(text);
    btn(hint, { icon: 'close', tip: t('Cancel'), key: 'Esc', click: () => call('editor.pick.cancel') });
    document.body.appendChild(hint);
    overlayNodes.push(hint);
  }
  if (s.placing) {
    const w = 420;
    const hint = el('div', 'placing');
    hint.style.left = Math.round(pr.width / 2 - w / 2) + 'px';
    hint.style.top = '58px';
    hint.style.width = w + 'px';
    hint.appendChild(icon('prefab'));
    const text = el('div', 'text');
    text.appendChild(el('div', 'name', s.placing + (s.placeYaw ? ', ' + num(s.placeYaw, 0) + '°' : '')));
    text.appendChild(el('div', 'how', t('Click places, mouse wheel rotates, Shift+Click keeps placing')));
    hint.appendChild(text);
    btn(hint, { icon: 'close', tip: t('Cancel placing'), key: 'Esc', click: () => call('editor.place.cancel') });
    document.body.appendChild(hint);
    overlayNodes.push(hint);
  }
}

function renderInspector(s) {
  const box = fill('props');
  if (s.point) renderPoint(box, s.point);
  else if (s.area) renderArea(box, s.area);
  else if (s.selected) renderCopy(box, s, s.selected);
  else renderEmpty(box);
}

/* Log and status bar */

function renderLog(s) {
  const lines = s.log || [];
  document.getElementById('logpane').className = ui.logOpen ? 'logpane dock' : 'logpane dock hidden';
  if (ui.logOpen) {
    const box = fill('lines');
    lines.forEach((l, i) => box.appendChild(el('div', i === lines.length - 1 ? 'l last' : 'l', l)));
    if (box.scrollToEnd) box.scrollToEnd();
  }
  const status = fill('status-log');
  status.appendChild(icon('log', 'small muted'));
  status.appendChild(el('div', 'text', lines.length ? lines[lines.length - 1] : t('No messages yet.')));
  const right = fill('status-right');
  const n = (s.keys || []).length;
  if (n > 0) right.appendChild(el('div', 'on', n === 1 ? t('1 object selected') : t('{0} objects selected', n)));
  const marks = s.bookmarks || [];
  if (marks.length) {
    const row = el('div', 'marks');
    row.appendChild(icon('bookmark', 'small muted'));
    for (const m of marks) {
      const chip = el('div', 'mark', m);
      tip(chip, t('Jump to stored camera {0}', m), String(m));
      chip.addEventListener('click', () => call('editor.bookmark', m));
      row.appendChild(chip);
    }
    right.appendChild(row);
  }
  right.appendChild(el('div', s.top ? 'on' : '', s.top ? t('Top view') : t('Camera {0} m/s', num(s.speed || 0, 1))));
}

function render(s) {
  if (!s) return;
  ui.last = s;
  hideTip();
  renderToolbar(s);
  renderTabs(s);
  renderTree(s);
  renderCatalog(s);
  if (!ui.editing) renderInspector(s);
  renderLog(s);
  renderOverlays(s);
}

/* A field being typed in keeps its inspector: a re-render would throw the typed text away. */
function watchFocus(input) {
  input.addEventListener('focus', () => { ui.editing = true; });
  input.addEventListener('blur', () => {
    ui.editing = false;
    if (ui.last) renderInspector(ui.last);
  });
}

const filter = document.getElementById('filter');
filter.addEventListener('input', (e) => {
  ui.filter = String(e.value !== undefined ? e.value : filter.value).trim().toLowerCase();
  render(ui.last);
});

const catSearch = document.getElementById('cat-search');
catSearch.addEventListener('focus', () => { ui.editing = true; });
catSearch.addEventListener('blur', () => { ui.editing = false; });
catSearch.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') call('editor.catalog.search', e.value !== undefined ? e.value : catSearch.value);
});

document.getElementById('status-log').addEventListener('click', () => { ui.logOpen = !ui.logOpen; render(ui.last); });

// A dock is a hit target only when the script listens to it; without this a click on an empty dock area would
// fall through to the world behind it.
for (const id of ['toolbar', 'left', 'left-collapsed', 'inspector', 'logpane', 'statusbar']) {
  document.getElementById(id).addEventListener('click', () => {});
}

s1.on('editor.changed', (payload) => render(parse(payload)));render(parse(s1.call('editor.state', '')));
