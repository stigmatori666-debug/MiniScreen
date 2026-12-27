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

// ── макет ──
let saved;
async function save() {
  const now = JSON.stringify(layout);
  if (now === saved) return;
  history.push(saved); if (history.length > 100) history.shift();
  saved = now; $('undo').disabled = false; $('error').textContent = '';
  try { await post(layoutUrl(), layout); } catch (e) { fail(e); }
  refresh();
}
async function undo() {
  if (!history.length) return;
  saved = history.pop(); layout = JSON.parse(saved); $('undo').disabled = !history.length;
  draw(); select(-1); showTheme();
  try { await post(layoutUrl(), layout); } catch (e) { fail(e); }
  refresh();
}
let loading = false;
function refresh() {
  if (loading) return;
  loading = true;
  const next = new Image();
  next.onload = () => { $('frame').src = next.src; loading = false; };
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
    place(box, w);
    box.onpointerdown = e => drag(e, box, w, i);
    $('stage').appendChild(box);
  }
}
function drag(e, box, w, i) {
  e.preventDefault();
  const rect = box.getBoundingClientRect();
  const resizing = i === selected && e.clientX > rect.right - 10 && e.clientY > rect.bottom - 10;
  select(i);
  const scale = layout.width / $('stage').clientWidth, start = {...w}, sx = e.clientX, sy = e.clientY;
  box.setPointerCapture(e.pointerId);
  // Части одного блока едут вместе.
  const mates = resizing || e.altKey || !w.options?.group ? [] : layout.widgets
    .map((other, n) => ({other, n, x:other.x, y:other.y}))
    .filter(m => m.n !== i && m.other.options?.group === w.options.group);
  box.onpointermove = m => {
    const dx = Math.round((m.clientX - sx)*scale), dy = Math.round((m.clientY - sy)*scale);
    if (resizing) {
      w.w = Math.max(10, start.w + dx); w.h = Math.max(10, start.h + dy);
      if (w.type === 'value') w.options.size = Math.max(8, Math.round(w.h / 1.45));
    } else {
      w.x = start.x + dx; w.y = start.y + dy;
      for (const m of mates) {
        m.other.x = m.x + dx; m.other.y = m.y + dy;
        place(document.querySelector(`.box[data-i="${m.n}"]`), m.other);
      }
    }
    place(box, w);
  };
  box.onpointerup = () => { box.onpointermove = null; select(i); save(); };
}

// ── настройки выбранного ──
function select(i) {
  selected = i;
  document.querySelectorAll('.box').forEach(b => b.classList.toggle('sel', +b.dataset.i === i));
  const w = layout.widgets[i], type = w && types[w.type], props = $('props');
  $('propsTitle').textContent = type ? 'Настройки: ' + type.title : 'Настройки';
  props.replaceChildren();
  if (!w) { props.innerHTML = '<p class="hint">Щёлкните по элементу на экране.</p>'; return; }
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
  for (const [key, title] of [['x','Слева'],['y','Сверху'],['w','Ширина'],['h','Высота']]) {
    const input = document.createElement('input');
    input.type = 'number'; input.value = w[key];
    input.onchange = () => { w[key] = Math.round(Number(input.value)); draw(); save(); };
    addRow(title, input);
  }
  const buttons = document.createElement('div');
  buttons.className = 'row';
  for (const [title, action] of [['Копия', copy], ['Ниже', () => move(-1)], ['Выше', () => move(1)], ['Удалить', remove]]) {
    const b = document.createElement('button');
    b.textContent = title; b.onclick = action; buttons.append(b);
  }
  props.append(buttons);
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
  function addRow(title, input) {
    const label = document.createElement('label');
    const text = document.createElement('span'); text.textContent = title;
    label.append(text, input); props.append(label);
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
  layout.widgets.push({type:type.type, x:Math.max(0, (layout.width-type.w)/2|0), y:Math.max(0, (layout.height-type.h)/2|0), w:type.w, h:type.h, options});
  selected = layout.widgets.length - 1; draw(); select(selected); save();
}
function remove() {
  if (selected < 0) return;
  const group = layout.widgets[selected].options?.group;
  if (group) layout.widgets = layout.widgets.filter(w => w.options?.group !== group);
  else layout.widgets.splice(selected, 1);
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
  selected = j; draw(); select(j); save();
}
document.addEventListener('keydown', e => {
  if (e.target.closest('input, select, textarea')) return;
  if (e.ctrlKey && e.code === 'KeyZ') { e.preventDefault(); undo(); return; }
  if (selected < 0) return;
  const step = e.shiftKey ? 10 : 1, w = layout.widgets[selected];
  const by = {ArrowLeft:['x',-step], ArrowRight:['x',step], ArrowUp:['y',-step], ArrowDown:['y',step]}[e.key];
  if (e.key === 'Delete') remove();
  else if (by) { e.preventDefault(); w[by[0]] += by[1]; draw(); select(selected); save(); }
});

// ── отправка ──
async function sendNow() {
  $('upload').disabled = true; $('screenStatus').textContent = 'Отправляю на экран…';
  await screenDo('upload', current);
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
  $('carouselIn').checked = !skipped.includes(current);
  showTheme(); draw(); select(-1); refresh();
}
function showTheme() {
  $('layoutTitle').value = layout.title;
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
  if ($('screenTheme').options.length !== s.themes.length + 1)
    $('screenTheme').replaceChildren(new Option('Тема на экране…', ''),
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
  $('autostart').checked = s.autostart; $('startInTray').checked = s.startInTray;
  skipped = s.carouselSkip; $('carouselSeconds').value = s.carouselSeconds; $('carouselIn').checked = !skipped.includes(current);
  $('carouselNext').disabled = !connected;
  $('liveFps').value = s.liveFps; $('pcThemes').checked = s.pcThemes; $('slide').checked = s.slide; $('remote').checked = s.remote;
  $('remoteLink').textContent = s.remoteLink ? 'Откройте на телефоне: ' + s.remoteLink + '. Ссылку никому не давайте.' : ''; await showScenes(s.scenes); $('cpuAlert').value = s.cpuAlert; $('gpuAlert').value = s.gpuAlert;
  const h = await (await send('api/health')).json();
  $('health').textContent = h.memoryMb ? `Расход: процессор ${h.cpu.toFixed(1)}%, память ${Math.round(h.memoryMb)} МБ. ${h.warning}` : '';
}
for (const id of ['autostart', 'startInTray'])
  $(id).onchange = async e => {
    try { await post('api/settings', {[id]: e.target.checked}); await programPoll(); } catch (err) { fail(err); }
  };
$('carouselSeconds').onchange = e => post('api/settings', {carouselSeconds: Number(e.target.value)}).catch(fail);
$('carouselIn').onchange = async e => {
  skipped = skipped.filter(id => id !== current);
  if (!e.target.checked) skipped.push(current);
  try { await post('api/settings', {carouselSkip: skipped}); } catch (err) { fail(err); }
};
$('carouselNext').onclick = () => screenDo('next');
$('city').onchange = e => post('api/settings', {city: e.target.value}).catch(fail);
$('pcThemes').onchange = e => post('api/settings', {pcThemes: e.target.checked}).then(programPoll).catch(fail);
$('animate').onchange = e => post('api/settings', {animate: e.target.checked}).catch(fail);
$('slide').onchange = e => post('api/settings', {slide: e.target.checked}).catch(fail);
for (const id of ['cpuAlert', 'gpuAlert'])
  $(id).onchange = e => post('api/settings', {[id]: Number(e.target.value)}).catch(fail);
$('remote').onchange = e => post('api/settings', {remote: e.target.checked}).then(programPoll).catch(fail);
$('liveFps').onchange = e => post('api/settings', {liveFps: Number(e.target.value)}).catch(fail);
// ── сцены ──
let scenes = [], sceneList = '';
async function showScenes(list) {
  const themes = await (await send('api/layouts')).json();
  const state = JSON.stringify([list, themes.map(t => t.title)]);
  if (state === sceneList || $('scenes').contains(document.activeElement)) return; // не мешаем вводу
  sceneList = state; scenes = list;
  const make = (tag, props) => Object.assign(document.createElement(tag), props);
  const field = (title, input) => { const l = make('label', {className: 'check'}); l.append(title, input); return l; };
  $('scenes').replaceChildren(...scenes.map((scene, i) => {
    const box = make('div', {className: 'panel'});
    const input = (type, key) => {
      const el = make('input', {type, value: scene[key]});
      el.onchange = () => { scene[key] = el.value.trim(); saveScenes(); };
      return el;
    };
    const light = make('select', {});
    for (const [v, t] of [[-1, 'не менять'], [0, 'выключить подсветку'], [5, '5%'], [15, '15%'], [30, '30%'], [60, '60%'], [100, '100%']])
      light.add(new Option(t, v));
    light.value = scene.brightness;
    light.onchange = () => { scene.brightness = Number(light.value); saveScenes(); };
    const remove = make('button', {type: 'button', textContent: 'Убрать'});
    remove.onclick = () => { scenes.splice(i, 1); saveScenes(); };
    box.append(input('text', 'name'), field('С', input('time', 'from')), field('До', input('time', 'to')),
      field('Программа', Object.assign(input('text', 'app'), {placeholder: 'game.exe'})), field('Яркость', light),
      ...themes.map(t => {
        const check = make('input', {type: 'checkbox', checked: scene.themes.includes(t.id)});
        check.onchange = () => {
          scene.themes = scene.themes.filter(id => id !== t.id);
          if (check.checked) scene.themes.push(t.id);
          saveScenes();
        };
        return field(check, t.title);
      }), remove);
    return box;
  }));
}
async function saveScenes() {
  try { await post('api/settings', {scenes}); document.activeElement.blur(); sceneList = ''; await programPoll(); } catch (e) { fail(e); }
}
const addScene = scene => { scenes.push({name: 'Сцена', from: '', to: '', app: '', themes: [], brightness: -1, ...scene}); saveScenes(); };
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
    $('error').textContent = r.shown ? '' : 'Добавьте элемент «Значение» → «Сообщение», чтобы его было видно.';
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
