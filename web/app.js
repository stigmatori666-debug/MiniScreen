'use strict';
const $ = id => document.getElementById(id);
let layout, types = {}, images = [], selected = -1, connected = false;
const history = [];
let current = localStorage.getItem('theme') || 'main';
const layoutUrl = () => 'api/layout?id=' + encodeURIComponent(current);

async function send(url, options) {
  const r = await fetch(url, options);
  if (!r.ok) throw new Error(await r.text() || r.status);
  return r;
}
const post = (url, body) => send(url, {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(body)});
const fail = e => $('error').textContent = e.message;

// ── видимые границы ──
// У цифр и надписей прямоугольник элемента больше самого текста (особенно у часов): рамка идёт по тексту.
let ink = [];
function shown(n) {
  const w = layout.widgets[n], r = ink[n];
  return r ? {x: w.x + r.dx, y: w.y + r.dy, w: r.w, h: r.h} : {x: w.x, y: w.y, w: w.w, h: w.h};
}
async function fit() {
  const id = current, all = await (await send('api/bounds?id=' + encodeURIComponent(id))).json();
  if (id !== current || dragging) return;
  ink = all.map((r, i) => r && layout.widgets[i] && {dx: r.x - layout.widgets[i].x, dy: r.y - layout.widgets[i].y, w: r.w, h: r.h});
  // Только двигаем рамки: пересборка настроек сбивала бы ввод в поле.
  document.querySelectorAll('.box').forEach(b => place(b, shown(+b.dataset.i)));
  onSelect();
}

// ── макет ──
let saved;
async function save() {
  const now = JSON.stringify(layout);
  if (now === saved) return;
  history.push(saved); if (history.length > 100) history.shift();
  saved = now; $('undo').disabled = false; $('error').textContent = '';
  try { await post(layoutUrl(), layout); } catch (e) { fail(e); }
  refresh(); fit().catch(fail);
}
async function undo() {
  if (!history.length) return;
  saved = history.pop(); layout = JSON.parse(saved); ink = []; $('undo').disabled = !history.length;
  draw(); select(-1); showTheme();
  try { await post(layoutUrl(), layout); } catch (e) { fail(e); }
  refresh(); fit().catch(fail);
}
let loading = false;
function refresh() {
  if (loading || dragging) return;
  loading = true;
  const next = new Image();
  next.onload = () => { if (!dragging) $('frame').src = next.src; loading = false; };
  next.onerror = () => loading = false;
  next.src = 'preview.png?id=' + encodeURIComponent(current) + '&t=' + Date.now();
}

// ── элементы поверх предпросмотра ──
function place(box, w) {
  Object.assign(box.style, {
    left:100*w.x/layout.width+'%', top:100*w.y/layout.height+'%',
    width:100*w.w/layout.width+'%', height:100*w.h/layout.height+'%'});
}
function draw() {
  document.querySelectorAll('.box').forEach(b => b.remove());
  const order = layout.widgets.map((w, i) => i)
    .sort((a, b) => !!types[layout.widgets[a].type]?.live - !!types[layout.widgets[b].type]?.live);
  for (const i of order) {
    const w = layout.widgets[i], box = document.createElement('div');
    box.className = 'box' + (i === selected ? ' sel' : '');
    box.dataset.i = i; box.title = types[w.type]?.title ?? w.type;
    place(box, shown(i));
    box.onpointerdown = e => drag(e, box, w, i);
    $('stage').appendChild(box);
  }
}
// Что едет вместе с элементом: части его блока, а за карточкой — всё, что лежит на ней.
const whole = o => o.w >= layout.width && o.h >= layout.height; // фон на весь экран
function company(i) {
  const w = layout.widgets[i];
  if (!w) return [];
  return layout.widgets.map((o, n) => n).filter(n => {
    const o = layout.widgets[n];
    if (n === i) return true;
    if (w.options?.group) return o.options?.group === w.options.group;
    const x = o.x + o.w/2, y = o.y + o.h/2;
    return w.type === 'panel' && n > i && !whole(w) && !whole(o) && o.w*o.h < w.w*w.h && x >= w.x && x <= w.x + w.w && y >= w.y && y <= w.y + w.h;
  });
}

// Перетаскивание: сервер отдаёт неподвижную часть и отдельно то, что тянут, поэтому элемент едет вместе с мышью.
let dragging = false;
const picture = query => new Promise((done, failed) => {
  const img = new Image();
  img.onload = () => done(img); img.onerror = failed;
  img.src = 'preview.png?id=' + encodeURIComponent(current) + query + '&t=' + Date.now();
});
// Линии, к которым прилипают края и середины: экран и остальные элементы.
function guides(moving, axis, size) {
  const full = axis === 'x' ? layout.width : layout.height, at = [0, full/2, full];
  layout.widgets.forEach((o, n) => {
    if (moving.includes(n) || (o.w >= layout.width && o.h >= layout.height)) return;
    const r = shown(n);
    at.push(r[axis], r[axis] + r[size]/2, r[axis] + r[size]);
  });
  return at;
}
function nearest(points, lines, reach) {
  let best = null;
  for (const p of points)
    for (const line of lines)
      if (Math.abs(line - p) <= reach && (!best || Math.abs(line - p) < Math.abs(best.by))) best = {by: line - p, line};
  return best;
}
function showGuide(axis, line) {
  const g = document.createElement('div');
  g.className = 'guide ' + axis;
  g.style[axis === 'x' ? 'left' : 'top'] = 100*line/(axis === 'x' ? layout.width : layout.height) + '%';
  $('stage').appendChild(g);
}
const clearGuides = () => document.querySelectorAll('.guide').forEach(g => g.remove());

function drag(e, box, w, i) {
  if (e.button !== 0 || dragging) return;
  e.preventDefault();
  const handle = i === selected ? e.target.dataset.h : undefined;
  select(i);
  box = document.querySelector(`.box[data-i="${i}"]`);
  const scale = layout.width / $('stage').clientWidth, sx = e.clientX, sy = e.clientY;
  if (!handle && whole(w)) return; // фон на весь экран мышью не сдвигаем
  const moving = handle || e.altKey ? [i] : company(i);
  const before = moving.map(n => ({n, ...layout.widgets[n], size: layout.widgets[n].options?.size}));
  const own = before.find(m => m.n === i), start = {...own, ...shown(i)}, inset = ink[i];
  const seen = moving.map(shown);
  const left = Math.min(...seen.map(m => m.x)), top = Math.min(...seen.map(m => m.y));
  const right = Math.max(...seen.map(m => m.x + m.w)), bottom = Math.max(...seen.map(m => m.y + m.h));
  $('quick').hidden = true;
  const list = moving.join(',');
  const images = Promise.all([picture('&skip=' + list), picture('&only=' + list)]).catch(() => null);
  let moved = false, sprite = null, tip = null, over = false;
  box.setPointerCapture(e.pointerId);

  function apply(m) {
    let dx = (m.clientX - sx)*scale, dy = (m.clientY - sy)*scale;
    const reach = m.ctrlKey ? -1 : 7*scale; // с Ctrl без прилипания
    clearGuides();
    if (handle) {
      let {x, y, w: width, h: height} = start;
      for (const [axis, size, low, high, d] of [['x','w','w','e',dx], ['y','h','n','s',dy]]) {
        const atLow = handle.includes(low), atHigh = handle.includes(high);
        if (!atLow && !atHigh) continue;
        let edge = (atLow ? start[axis] : start[axis] + start[size]) + d;
        const snap = nearest([edge], guides(moving, axis, size), reach);
        if (snap) { edge += snap.by; showGuide(axis, snap.line); }
        edge = Math.round(edge);
        const from = atLow ? Math.min(edge, start[axis] + start[size] - 10) : start[axis];
        const to = atLow ? start[axis] + start[size] : Math.max(edge, start[axis] + 10);
        if (axis === 'x') { x = from; width = to - from; } else { y = from; height = to - from; }
      }
      if (inset) {
        // Рамка по тексту: растёт текст целиком, противоположный край стоит на месте.
        const f = /[ns]/.test(handle) ? height/start.h : width/start.w;
        const nw = start.w*f, nh = start.h*f;
        x = handle.includes('w') ? start.x + start.w - nw : start.x;
        y = handle.includes('n') ? start.y + start.h - nh : start.y;
        width = nw; height = nh;
        const size = (own.size ?? types[w.type].fields.find(o => o.key === 'size').default) * f;
        w.options.size = Math.max(8, Math.round(size));
        ink[i] = {dx: inset.dx*f, dy: inset.dy*f, w: width, h: height};
        Object.assign(w, {x: Math.round(x - ink[i].dx), y: Math.round(y - ink[i].dy), w: Math.max(1, Math.round(own.w*f)), h: Math.max(1, Math.round(own.h*f))});
      } else {
        Object.assign(w, {x, y, w: Math.round(width), h: Math.round(height)});
        if (w.type === 'value') w.options.size = Math.max(8, Math.round(w.h / 1.45));
      }
      place(box, {x, y, w: width, h: height});
      if (sprite) {
        sprite.style.transformOrigin = `${100*start.x/layout.width}% ${100*start.y/layout.height}%`;
        sprite.style.transform = `translate(${(x - start.x)/scale}px, ${(y - start.y)/scale}px) scale(${width/start.w}, ${height/start.h})`;
      }
    } else {
      if (m.shiftKey) { if (Math.abs(dx) > Math.abs(dy)) dy = 0; else dx = 0; } // строго по прямой
      for (const [axis, size, low, high] of [['x','w',left,right], ['y','h',top,bottom]]) {
        let d = axis === 'x' ? dx : dy;
        const snap = nearest([low + d, (low + high)/2 + d, high + d], guides(moving, axis, size), reach);
        if (snap) { d += snap.by; showGuide(axis, snap.line); }
        const full = axis === 'x' ? layout.width : layout.height;
        d = Math.round(Math.min(Math.max(d, Math.min(-low, 0)), Math.max(full - high, 0)));
        if (axis === 'x') dx = d; else dy = d;
      }
      for (const b of before) {
        const o = layout.widgets[b.n];
        o.x = b.x + dx; o.y = b.y + dy;
        place(document.querySelector(`.box[data-i="${b.n}"]`), shown(b.n));
      }
      if (sprite) sprite.style.transform = `translate(${dx/scale}px, ${dy/scale}px)`;
    }
    tip.textContent = handle ? `${w.w} × ${w.h}` : `${w.x}, ${w.y}`;
  }
  let last = null;
  async function begin() {
    moved = dragging = true;
    tip = document.createElement('span'); tip.className = 'tip'; box.appendChild(tip);
    const got = await images;
    if (!got || over) return;
    $('frame').src = got[0].src;
    const clip = document.createElement('div');
    clip.className = 'sprite';
    got[1].alt = '';
    clip.appendChild(got[1]);
    $('stage').insertBefore(clip, document.querySelector('.box'));
    sprite = got[1];
    apply(last);
  }
  async function finish(cancel) {
    if (over) return;
    over = true;
    box.onpointermove = box.onpointerup = box.onpointercancel = box.onlostpointercapture = null;
    document.removeEventListener('keydown', escape);
    clearGuides(); tip?.remove();
    if (!moved) return;
    if (cancel)
      for (const b of before) {
        Object.assign(layout.widgets[b.n], {x: b.x, y: b.y, w: b.w, h: b.h});
        if (b.size !== undefined) layout.widgets[b.n].options.size = b.size;
      }
    if (cancel) ink[i] = inset;
    draw(); select(i);
    await save();
    // Отпущенный элемент остаётся на месте, пока не придёт настоящая картинка.
    try { $('frame').src = (await picture('')).src; await $('frame').decode(); } catch { }
    document.querySelectorAll('.sprite').forEach(s => s.remove());
    dragging = false;
  }
  const escape = k => { if (k.key === 'Escape') finish(true); };
  document.addEventListener('keydown', escape);
  box.onpointermove = m => {
    last = m;
    if (!moved) { if (Math.hypot(m.clientX - sx, m.clientY - sy) < 3) return; begin(); }
    apply(m);
  };
  box.onpointerup = box.onlostpointercapture = () => finish(false);
  box.onpointercancel = () => finish(true);
}

// ── настройки выбранного ──
function select(i) {
  selected = i;
  const together = company(i);
  document.querySelectorAll('.box').forEach(b => {
    const n = +b.dataset.i;
    b.classList.toggle('sel', n === i);
    b.classList.toggle('mate', n !== i && together.includes(n));
    b.querySelectorAll('.handle').forEach(h => h.remove());
    if (n === i)
      for (const h of ['nw','n','ne','e','se','s','sw','w']) {
        const dot = document.createElement('i');
        dot.className = 'handle ' + h; dot.dataset.h = h; b.appendChild(dot);
      }
  });
  const w = layout.widgets[i], type = w && types[w.type], props = $('props');
  $('propsTitle').textContent = type ? type.title : 'Настройки';
  props.replaceChildren();
  onSelect();
  if (!w) return;
  w.options ??= {};
  for (const f of type?.fields ?? []) {
    let input;
    if (f.kind === 'select' || f.kind === 'image') {
      input = document.createElement('select');
      const choices = f.kind === 'image' ? [{value:'', title:'— нет —'}, ...images.map(n => ({value:n, title:n}))] : f.choices;
      input.append(...choices.map(c => new Option(c.title, c.value)));
    } else {
      input = document.createElement('input');
      input.type = f.kind;
    }
    input.value = w.options[f.key] ?? f.default;
    input.onchange = () => {
      w.options[f.key] = f.kind === 'number' ? Number(input.value) : input.value;
      save();
    };
    addRow(f.title, input);
    if (f.kind === 'image') {
      const file = document.createElement('input');
      file.type = 'file'; file.accept = 'image/png,image/jpeg';
      file.onchange = () => uploadImage(file.files[0], w, f.key);
      addRow('Загрузить свою', file);
    }
  }
  const pos = document.createElement('div');
  pos.className = 'pos';
  for (const [key, title] of [['x','Слева'],['y','Сверху'],['w','Ширина'],['h','Высота']]) {
    const input = document.createElement('input');
    input.type = 'number'; input.value = w[key];
    input.onchange = () => { w[key] = Math.round(Number(input.value)); draw(); save(); };
    addRow(title, input, pos);
  }
  props.append(pos);
  const buttons = document.createElement('div');
  buttons.className = 'row';
  for (const [title, action] of [['Копия', copy], ['Ниже', () => move(-1)], ['Выше', () => move(1)]]) {
    const b = document.createElement('button');
    b.textContent = title; b.onclick = action; buttons.append(b);
  }
  const drop = document.createElement('button');
  drop.textContent = '🗑 Убрать с экрана'; drop.className = 'danger big'; drop.onclick = remove;
  props.append(buttons, drop);
  if (w.options.group) {
    const apart = document.createElement('button');
    apart.textContent = 'Разделить блок';
    apart.onclick = () => {
      const group = w.options.group;
      for (const other of layout.widgets) if (other.options?.group === group) delete other.options.group;
      select(selected); save();
    };
    buttons.append(apart);
  }
  function addRow(title, input, to = props) {
    const label = document.createElement('label');
    const text = document.createElement('span'); text.textContent = title;
    label.append(text, input); to.append(label);
  }
}
async function uploadImage(file, w, key) {
  if (!file) return;
  try {
    const r = await send('api/images?name=' + encodeURIComponent(file.name), {method:'POST', headers:{'Content-Type':file.type}, body:file});
    w.options[key] = await r.json();
    images = await (await send('api/images')).json();
    select(selected); save();
  } catch (e) { fail(e); }
}
function add(type) {
  const options = Object.fromEntries(type.fields.map(f => [f.key, f.default]));
  ink = [];
  layout.widgets.push({type:type.type, x:Math.max(0, (layout.width-type.w)/2|0), y:Math.max(0, (layout.height-type.h)/2|0), w:type.w, h:type.h, options});
  selected = layout.widgets.length - 1; draw(); select(selected); save();
}
function remove() {
  if (selected < 0) return;
  onRemove(company(selected));
  const group = layout.widgets[selected].options?.group;
  if (group) layout.widgets = layout.widgets.filter(w => w.options?.group !== group);
  else layout.widgets.splice(selected, 1);
  ink = [];
  selected = -1; draw(); select(-1); save();
}
function copy() {
  if (selected < 0) return;
  const c = structuredClone(layout.widgets[selected]); c.x += 20; c.y += 20;
  delete c.options?.group;
  layout.widgets.push(c); selected = layout.widgets.length - 1; draw(); select(selected); save();
}
function move(step) {
  const j = selected + step, list = layout.widgets;
  if (selected < 0 || j < 0 || j >= list.length) return;
  [list[selected], list[j]] = [list[j], list[selected]];
  [ink[selected], ink[j]] = [ink[j], ink[selected]];
  selected = j; draw(); select(j); save();
}
document.addEventListener('keydown', e => {
  if (e.target.closest('input, select, textarea')) return;
  if (e.ctrlKey && e.code === 'KeyZ') { e.preventDefault(); undo(); return; }
  if (selected < 0) return;
  const step = e.shiftKey ? 10 : 1, w = layout.widgets[selected];
  const by = {ArrowLeft:['x',-step], ArrowRight:['x',step], ArrowUp:['y',-step], ArrowDown:['y',step]}[e.key];
  if (e.key === 'Delete') remove();
  else if (e.key === 'Escape' && !dragging) select(-1);
  else if (by) { e.preventDefault(); w[by[0]] += by[1]; draw(); select(selected); save(); }
});

// ── отправка ──
async function sendNow() {
  $('upload').disabled = true; $('screenStatus').textContent = 'Отправляю на экран…';
  await screenDo('upload', current);
  if (!$('error').textContent) done($('upload'));
  $('upload').disabled = false;
}

// ── темы ──
async function openTheme(id) {
  const list = await (await send('api/layouts')).json();
  current = list.some(t => t.id === id) ? id : 'main';
  localStorage.setItem('theme', current);
  $('layoutSelect').replaceChildren(...list.map(t => new Option(t.title, t.id)));
  $('layoutSelect').value = current;
  $('layoutDelete').disabled = current === 'main';
  layout = await (await send(layoutUrl())).json();
  saved = JSON.stringify(layout);
  history.length = 0; $('undo').disabled = true;
  ink = [];
  showTheme(); draw(); select(-1); refresh(); fit().catch(fail);
}
function showTheme() {
  $('layoutTitle').value = layout.title;
  $('autoName').textContent = 'Тема «' + layout.title + '». Переключает программа; тему сначала отправьте на экран.';
  for (const k of ['from', 'to', 'app']) $('auto' + k[0].toUpperCase() + k.slice(1)).value = layout.auto[k];
}
$('layoutSelect').onchange = e => openTheme(e.target.value).catch(fail);
$('layoutCopy').onclick = async () => {
  try { await openTheme(await (await send('api/layouts?from=' + current, {method:'POST'})).json()); } catch (e) { fail(e); }
};
$('layoutDelete').onclick = async () => {
  if (!confirm('Удалить тему «' + layout.title + '»?')) return;
  try { await send('api/layouts?id=' + current, {method:'DELETE'}); await openTheme('main'); } catch (e) { fail(e); }
};
$('layoutTitle').onchange = async e => {
  layout.title = e.target.value.trim() || 'Без названия';
  await save(); $('layoutSelect').selectedOptions[0].textContent = layout.title;
};
for (const [id, key] of [['autoFrom','from'], ['autoTo','to'], ['autoApp','app']])
  $(id).onchange = e => { layout.auto[key] = e.target.value.trim(); save(); };

// ── экран ──
function showScreen(s) {
  connected = s.connected;
  $('screenStatus').textContent = s.status;
  $('connect').textContent = connected ? 'Отключить экран' : 'Подключить экран';
  $('live').hidden = $('screenTheme').hidden = $('lightRow').hidden = $('upload').hidden = !connected;
  $('liveOff').hidden = connected;
  if ($('screenTheme').options.length !== s.themes.length + 1)
    $('screenTheme').replaceChildren(new Option('Темы самого экрана…', ''),
      ...s.themes.map(t => new Option(t.split('/').pop().replace('.Theme',''), t)));
}
async function screenDo(action, value) {
  try { showScreen(await (await post('api/screen', {action, value})).json()); $('error').textContent = ''; }
  catch (e) { fail(e); }
}
$('connect').onclick = () => screenDo(connected ? 'disconnect' : 'connect');
$('screenTheme').onchange = e => e.target.value && screenDo('theme', e.target.value);
$('light').value = localStorage.getItem('light') || 30;
$('light').onchange = e => { localStorage.setItem('light', e.target.value); screenDo('brightness', e.target.value); };
// ── программа ──
let skipped = [];
async function programPoll() {
  const s = await (await send('api/settings')).json();
  if (document.activeElement !== $('city')) $('city').value = s.city;
  $('animate').checked = s.animate;
  $('rotation').value = s.rotation; $('gameFrames').value = s.gameFrames; $('gameMode').checked = s.gameMode;
  $('steamAuto').checked = s.steamAuto; $('claudeAuto').checked = s.claudeAuto; showClaude(await (await send('api/claude/link')).json());
  $('autostart').checked = s.autostart; $('startInTray').checked = s.startInTray;
  skipped = s.carouselSkip; $('carouselSeconds').value = s.carouselSeconds;
  $('carouselNext').disabled = !connected;
  $('liveFps').value = s.liveFps; $('pcThemes').checked = s.pcThemes; $('slide').checked = s.slide; $('remote').checked = s.remote;
  showPhones(s); await showScenes(s.scenes); $('cpuAlert').value = s.cpuAlert; $('gpuAlert').value = s.gpuAlert;
  const h = await (await send('api/health')).json();
  $('health').textContent = h.memoryMb ? `Расход: процессор ${h.cpu.toFixed(1)}%, память ${Math.round(h.memoryMb)} МБ. ${h.warning}` : '';
}
for (const id of ['autostart', 'startInTray'])
  $(id).onchange = async e => {
    try { await post('api/settings', {[id]: e.target.checked}); await programPoll(); } catch (err) { fail(err); }
  };
$('carouselSeconds').onchange = e => post('api/settings', {carouselSeconds: Number(e.target.value)}).catch(fail);
$('carouselNext').onclick = () => screenDo('next');
$('city').onchange = e => post('api/settings', {city: e.target.value}).catch(fail);
$('pcThemes').onchange = e => post('api/settings', {pcThemes: e.target.checked}).then(programPoll).catch(fail);
$('animate').onchange = e => post('api/settings', {animate: e.target.checked}).catch(fail);
function showClaude(c) {
  $('claudeConnect').hidden = c.connected; $('claudeDisconnect').hidden = !c.connected;
  $('claudeState').textContent = c.connected
    ? 'Подключён.' + (c.limits ? '' : ' Лимиты не придут: строка состояния уже занята.') + ' Уже открытые сеансы Claude перезапустите.'
    : 'Кнопка допишет в настройки Claude, куда сообщать о работе. Копия прежних настроек сохранится.';
}
const linkClaude = action => post('api/claude/link', {action}).then(r => r.json()).then(showClaude).catch(fail);
$('claudeConnect').onclick = () => linkClaude('connect');
$('claudeDisconnect').onclick = () => linkClaude('disconnect');
$('steamAuto').onchange = e => post('api/settings', {steamAuto: e.target.checked}).catch(fail);
$('claudeAuto').onchange = e => post('api/settings', {claudeAuto: e.target.checked}).catch(fail);
$('rotation').onchange = e => post('api/settings', {rotation: +e.target.value}).catch(fail);
$('gameFrames').onchange = e => post('api/settings', {gameFrames: +e.target.value}).catch(fail);
$('gameMode').onchange = e => post('api/settings', {gameMode: e.target.checked}).catch(fail);
$('heartsShow').onclick = () => post('api/gallery', {action: 'play', value: 'secret'}).then(() => done($('heartsShow'))).catch(fail);
$('slide').onchange = e => post('api/settings', {slide: e.target.checked}).catch(fail);
for (const id of ['cpuAlert', 'gpuAlert'])
  $(id).onchange = e => post('api/settings', {[id]: Number(e.target.value)}).catch(fail);
$('remote').onchange = e => post('api/settings', {remote: e.target.checked}).then(programPoll).catch(fail);
function showPhones(s) {
  $('pairPhone').hidden = !s.remote;
  $('remoteLink').textContent = !s.remote ? ''
    : (s.pairCode ? `Код для телефона: ${s.pairCode} (5 минут). ` : '') + `Адрес компьютера: ${s.remoteAddress || 'нет сети'}`;
  $('phones').replaceChildren(...(s.phones || []).map(p => {
    const b = document.createElement('button');
    b.type = 'button'; b.textContent = `✕ Отвязать «${p.name}»`;
    b.onclick = () => phones('remove', p.id);
    return b;
  }));
}
const phones = (action, value) => post('api/phones', {action, value}).then(r => r.json()).then(showPhones).catch(fail);
$('pairPhone').onclick = () => phones('code');
$('liveFps').onchange = e => post('api/settings', {liveFps: Number(e.target.value)}).catch(fail);
// ── сцены ──
let scenes = [], sceneList = '';
async function showScenes(list) {
  const themes = await (await send('api/layouts')).json();
  const state = JSON.stringify([list, themes.map(t => t.title)]);
  if (state === sceneList || $('scenes').contains(document.activeElement)) return; // не мешаем вводу
  sceneList = state; scenes = list;
  drawScenes(themes);
}
let scenePage = 0;
function drawScenes(themes) {
  const make = (tag, props, ...children) => { const el = Object.assign(document.createElement(tag), props); el.append(...children); return el; };
  const line = (...children) => make('div', {className: 'line'}, ...children);
  const pages = Math.max(1, Math.ceil(scenes.length / 2));
  scenePage = Math.min(scenePage, pages - 1);
  pager($('scenePager'), scenePage, pages, p => { scenePage = p; drawScenes(themes); });
  if (!scenes.length) {
    $('scenes').replaceChildren(make('p', {className: 'hint', textContent: 'Сцена включается по часам или пока запущена программа: листает выбранные темы и ставит яркость.'}));
    return;
  }
  $('scenes').replaceChildren(...scenes.slice(scenePage * 2, scenePage * 2 + 2).map((scene, n) => {
    const i = scenePage * 2 + n;
    const input = (type, key, props = {}) => {
      const el = make('input', {type, value: scene[key], ...props});
      el.onchange = () => { scene[key] = el.value.trim(); saveScenes(); };
      return el;
    };
    const light = make('select', {});
    for (const [v, t] of [[-1, 'яркость не менять'], [0, 'подсветка выключена'], [5, 'яркость 5%'], [15, 'яркость 15%'], [30, 'яркость 30%'], [60, 'яркость 60%'], [100, 'яркость 100%']])
      light.add(new Option(t, v));
    light.value = scene.brightness;
    light.onchange = () => { scene.brightness = Number(light.value); saveScenes(); };
    const remove = make('button', {type: 'button', textContent: 'Убрать', className: 'danger'});
    remove.onclick = () => { scenes.splice(i, 1); saveScenes(); };
    const picks = themes.map(t => {
      const b = make('button', {type: 'button', textContent: t.title, className: scene.themes.includes(t.id) ? 'on' : ''});
      b.onclick = () => {
        scene.themes = scene.themes.includes(t.id) ? scene.themes.filter(id => id !== t.id) : [...scene.themes, t.id];
        saveScenes();
      };
      return b;
    });
    return make('div', {className: 'card'}, line(input('text', 'name'), remove),
      line('с', input('time', 'from'), 'до', input('time', 'to')),
      line(input('text', 'app', {placeholder: 'программа, напр. game.exe'}), light),
      make('div', {className: 'pick'}, ...picks));
  }));
}
async function saveScenes() {
  try { await post('api/settings', {scenes}); document.activeElement.blur(); sceneList = ''; await programPoll(); } catch (e) { fail(e); }
}
const addScene = scene => { scenePage = 99; scenes.push({name: 'Сцена', from: '', to: '', app: '', themes: [], brightness: -1, ...scene}); saveScenes(); };
$('sceneAdd').onclick = () => addScene({});
$('sceneNight').onclick = () => addScene({name: 'Ночь', from: '23:00', to: '08:00', brightness: 5});
$('sceneGame').onclick = () => addScene({name: 'Игра', themes: ['game'], app: 'game.exe'});

// ── обновления ──
function showUpdate(s, checked) {
  $('version').textContent = 'Версия ' + s.current + (s.latest ? `. Есть новая: ${s.latest}` : checked ? '. Это самая новая.' : '')
    + (s.installed ? '' : ' (копия для разработки, не обновляется)');
  $('updateInstall').hidden = !(s.latest && s.installed);
  $('updateRollback').hidden = !s.canRollBack;
}
async function update(action, text) {
  $('version').textContent = text;
  try { showUpdate(await (await post('api/update', {action})).json(), action === 'check'); }
  catch (e) { fail(e); showUpdate(await (await send('api/update')).json()); }
}
$('updateCheck').onclick = () => update('check', 'Проверяю…');
$('updateInstall').onclick = () => update('install', 'Скачиваю, программа перезапустится…');
$('updateRollback').onclick = () => confirm('Вернуть прошлую версию?') && update('rollback', 'Возвращаю…');
send('api/update').then(r => r.json()).then(s => showUpdate(s)).catch(fail);
// ── живая картинка ──
let liveOn = false, liveBusy = false;
function showLive(s) {
  if (s.source === 'themes') s = {...s, on:false}; // это обычный показ темы, а не ролик
  liveOn = s.on;
  if (!liveBusy) $('liveStatus').textContent = !s.on ? '' : s.source === 'calibrate' ? 'идёт настройка цвета' : s.fps ? Math.round(s.fps) + ' кадров в секунду' : 'запускается';
  $('liveStop').disabled = liveBusy || !s.on;
  $('liveStart').disabled = $('liveColor').disabled = liveBusy;
  $('liveColumns').hidden = !(s.on && s.source === 'calibrate');
}
async function liveDo(body, text) {
  liveBusy = true; $('liveStatus').textContent = text; showLive({on:liveOn});
  let state;
  try { state = await (await post('api/live', body)).json(); $('error').textContent = ''; }
  catch (e) { fail(e); }
  liveBusy = false;
  try { showLive(state || await (await send('api/live')).json()); } catch (e) { fail(e); }
}
async function listSources() {
  const chosen = $('liveSource').value || 'youtube';
  const windows = await (await send('api/live/windows')).json();
  $('liveSource').replaceChildren(new Option('Ролик YouTube', 'youtube'), new Option('Весь монитор', 'monitor'), new Option('Второй монитор', 'screen2'),
    ...windows.map(w => new Option('Окно: ' + w.title, w.id)));
  $('liveSource').value = chosen;
  if ($('liveSource').selectedIndex < 0) $('liveSource').value = 'youtube';
  showSource();
}
function showSource() { $('liveLink').hidden = $('liveSoundRow').hidden = $('liveSource').value !== 'youtube'; }
$('liveSource').onchange = showSource;
$('liveSource').onpointerenter = () => listSources().catch(fail);
$('liveForm').onsubmit = e => {
  e.preventDefault();
  const value = $('liveSource').value;
  liveDo(value === 'youtube' ? {action:'youtube', value:$('liveLink').value, sound:$('liveSound').checked} : {action:'start', value}, 'запускается, секунд десять');
};
$('liveStop').onclick = () => liveDo({action:'stop'}, 'останавливаю');
$('liveColor').onclick = () => liveDo({action:'start', value:'calibrate'}, 'показываю таблицу');
for (let i = 1; i <= 8; i++) {
  const b = document.createElement('button');
  b.textContent = i; b.onclick = async () => { await liveDo({action:'calibrated', value:String(i)}, 'сохраняю'); await liveDo({action:'stop'}, 'цвет настроен'); };
  document.querySelector('#liveColumns .row').append(b);
}

$('upload').onclick = sendNow;
$('undo').onclick = undo;
$('messageForm').onsubmit = async e => {
  e.preventDefault();
  try {
    const r = await (await post('api/message', {text:$('message').value})).json();
    $('error').textContent = r.shown ? '' : 'Чтобы сообщение было видно, добавьте на экран «Значение» → «Сообщение».';
    setTimeout(refresh, 100);
  } catch (err) { fail(err); }
};

(async () => {
  try {
    for (const t of await (await send('api/widgets')).json()) {
      types[t.type] = t;
      const b = document.createElement('button');
      b.textContent = '+ ' + t.title; b.onclick = () => add(t);
      $(t.live ? 'paletteLive' : 'paletteStatic').append(b);
    }
    images = await (await send('api/images')).json();
    await openTheme(current); setInterval(refresh, 1000);
    const poll = async () => {
      showScreen(await (await send('api/screen')).json());
      if (!liveBusy) showLive(await (await send('api/live')).json());
    };
    await listSources();
    await programPoll(); setInterval(() => programPoll().catch(fail), 5000);
    await poll(); setInterval(() => poll().catch(fail), 3000);
  } catch (e) { fail(e); }
})();
