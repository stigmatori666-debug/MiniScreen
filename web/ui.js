'use strict';
// Разделы окна, список «Сейчас на экране», карточки тем, нампад и голос. Ничего не прокручивается:
// что не помещается, листается страницами.
(() => {
  const make = (tag, props = {}, ...children) => {
    const el = Object.assign(document.createElement(tag), props);
    el.append(...children);
    return el;
  };

  function pager(node, page, pages, go) {
    node.replaceChildren();
    if (pages < 2) return;
    node.append(
      make('button', {textContent:'‹', disabled: page === 0, onclick: () => go(page - 1)}),
      `${page + 1} из ${pages}`,
      make('button', {textContent:'›', disabled: page >= pages - 1, onclick: () => go(page + 1)}));
  }
  window.pager = pager;

  // ── оживление ──
  // Волна от щелчка.
  addEventListener('pointerdown', e => {
    const b = e.target.closest('button');
    if (!b || b.disabled) return;
    const r = b.getBoundingClientRect(), size = 2 * Math.max(r.width, r.height);
    const wave = make('em', {className: 'wave'});
    Object.assign(wave.style, {width: size + 'px', height: size + 'px', left: e.clientX - r.left - size/2 + 'px', top: e.clientY - r.top - size/2 + 'px'});
    b.append(wave);
    wave.onanimationend = () => wave.remove();
  });
  // Появление по очереди.
  window.cascade = nodes => [...nodes].forEach((n, i) => n.animate(
    [{opacity:0, transform:'translateY(14px) scale(.96)'}, {opacity:1, transform:'none'}],
    {duration:320, delay:i*35, easing:'cubic-bezier(.2,.9,.3,1.2)', fill:'backwards'}));
  // Убранный элемент растворяется на месте, и его можно вернуть одним щелчком.
  let toastTimer;
  window.onRemove = indexes => {
    for (const n of indexes) {
      const ghost = make('div', {className: 'ghost'});
      place(ghost, shown(n));
      $('stage').append(ghost);
      ghost.onanimationend = () => ghost.remove();
    }
    const toast = $('toast');
    $('toastText').textContent = 'Убрано с экрана';
    toast.hidden = true; void toast.offsetWidth; toast.hidden = false; // полоска времени начинается заново
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toast.hidden = true, 5000);
  };
  $('toastUndo').onclick = () => { $('toast').hidden = true; undo(); };
  window.done = button => {
    button.classList.add('done');
    setTimeout(() => button.classList.remove('done'), 1600);
  };
  function mark() {
    const on = document.querySelector('#nav button.on');
    Object.assign($('navMark').style, {top: on.offsetTop + 'px', height: on.offsetHeight + 'px'});
  }
  addEventListener('resize', mark);
  mark();

  // ── разделы ──
  function open(name) {
    document.querySelectorAll('#nav button').forEach(b => b.classList.toggle('on', b.dataset.page === name));
    document.querySelectorAll('.page').forEach(p => p.classList.toggle('on', p.id === 'page-' + name));
    if (name === 'themes') { watching++; picked = null; themes().catch(fail); }
    if (name === 'control') control().catch(fail);
    if (name === 'editor') onScreen();
    mark();
    if (name !== 'themes') cascade(document.querySelectorAll(`#page-${name} .card`));
  }
  document.querySelectorAll('#nav button').forEach(b => b.onclick = () => open(b.dataset.page));

  // Окно можно открыть сразу на нужном месте (POST /api/window?section=tv): раздел, прокрутка и курсор в поле.
  const places = {tv: ['control', 'tvKey']};
  function jump() {
    const place = places[location.hash.slice(1)];
    if (!place) return;
    open(place[0]);
    setTimeout(() => { const box = $(place[1]); box.closest('.card').scrollIntoView({block: 'center'}); box.focus(); }, 700);
  }
  addEventListener('hashchange', jump);
  setTimeout(jump, 300);

  // ── «Сейчас на экране» ──
  let onPage = 0, seenSelected = -1;
  function entries() {
    const seen = new Set(), list = [];
    layout.widgets.forEach((w, i) => {
      const group = w.options?.group;
      if (group) { if (seen.has(group)) return; seen.add(group); }
      list.push({i, group, title: nameOf(w, group)});
    });
    return list;
  }
  function nameOf(w, group) {
    if (group) w = layout.widgets.find(o => o.options?.group === group && o.type === 'value') ?? w;
    const title = types[w.type]?.title ?? w.type;
    if (w.type === 'value') {
      const field = types.value?.fields.find(f => f.key === 'data');
      return field?.choices.find(c => c.value === (w.options?.data ?? field.default))?.title ?? title;
    }
    const own = w.options?.label || w.options?.text;
    return own ? `${title}: ${own}` : title;
  }
  function onScreen() {
    if (!layout) return;
    const box = $('onList'), list = entries(), together = company(selected);
    const chips = list.map(e => {
      const chip = make('span', {className: 'item' + (together.includes(e.i) && selected >= 0 ? ' sel' : '')},
        make('button', {textContent: e.title, title: e.title, onclick: () => select(e.i)}),
        make('button', {textContent: '✕', title: 'Убрать с экрана', onclick: () => { selected = e.i; remove(); }}));
      return chip;
    });
    box.replaceChildren(...chips);
    // Делим на страницы по две строки: сколько входит, зависит от ширины окна.
    const tops = [...new Set(chips.map(c => c.offsetTop))];
    const rows = Math.max(1, Math.floor((box.parentElement.clientHeight - 34) / 36));
    const pages = Math.max(1, Math.ceil(tops.length / rows));
    const at = list.findIndex(e => together.includes(e.i));
    if (selected >= 0 && selected !== seenSelected && at >= 0) onPage = Math.floor(tops.indexOf(chips[at].offsetTop) / rows);
    seenSelected = selected;
    onPage = Math.min(onPage, pages - 1);
    chips.forEach(c => c.hidden = Math.floor(tops.indexOf(c.offsetTop) / rows) !== onPage);
    pager($('onPager'), onPage, pages, p => { onPage = p; onScreen(); });
  }

  // Кнопка «Убрать» прямо над выбранным элементом и настройки вместо палитры.
  window.onSelect = () => {
    const w = layout.widgets[selected], quick = $('quick');
    $('propsPane').hidden = !w; $('addPane').hidden = !!w;
    quick.hidden = !w;
    if (w) {
      const rects = company(selected).map(n => shown(n));
      const left = Math.min(...rects.map(r => r.x)), right = Math.max(...rects.map(r => r.x + r.w));
      const top = Math.min(...rects.map(r => r.y)), bottom = Math.max(...rects.map(r => r.y + r.h));
      const above = top > 70;
      quick.style.left = Math.min(92, Math.max(8, 100 * (left + right) / 2 / layout.width)) + '%';
      quick.style.top = above ? `calc(${100 * top / layout.height}% - 42px)` : `calc(${Math.min(88, 100 * bottom / layout.height)}% + 8px)`;
    }
    onScreen();
  };
  $('quickRemove').onclick = () => remove();
  $('propsClose').onclick = () => select(-1);
  addEventListener('resize', onScreen);

  // ── оформление ──
  // Карточки строятся по списку от программы: новая тема или сценка появляется здесь сама.
  const LOOKS = [
    ['Темы', 'Щёлкните по теме, и она сразу появится на экране. Наведите мышь, чтобы увидеть её в движении.'],
    ['Прощание', 'Что показать на экране, когда выключается компьютер.'],
    ['Сценки', 'Короткие анимации поверх темы. Выбранная идёт по секретному слову и клавише.']];
  let look = 0, themePage = 0, gallery = null, picked = null, watching = 0;
  const lookPill = make('span', {className: 'pill'});
  $('lookTabs').append(lookPill, ...LOOKS.map(([title], n) => make('button', {type: 'button', textContent: title,
    onclick: () => { look = n; themePage = 0; picked = null; themes().catch(fail); }})));

  const themeUrl = (id, w) => `preview.jpg?id=${encodeURIComponent(id)}&w=${w}&t=${Date.now()}`;
  const sceneUrl = (id, t, w) => `scene.jpg?id=${encodeURIComponent(id)}&t=${t.toFixed(3)}&w=${w}`;
  const pageOpen = () => $('page-themes').classList.contains('on') && !document.hidden;

  // Просит следующий кадр, когда пришёл прошлый, пока active() — правда. Скрытое окно ничего не просит.
  function animate(img, next, active) {
    const step = () => {
      if (!active()) return;
      if (!pageOpen()) { setTimeout(step, 400); return; }
      const started = performance.now(), frame = new Image();
      const again = () => setTimeout(step, Math.max(0, 50 - (performance.now() - started)));
      frame.onload = () => { if (active()) img.src = frame.src; again(); };
      frame.onerror = () => setTimeout(step, 1000);
      frame.src = next();
    };
    step();
  }
  const player = (item, w) => {
    if (item.kind === 'theme') return () => themeUrl(item.id, w);
    const from = performance.now(), length = item.farewell ? 4.6 : 10.6;
    return () => sceneUrl(item.id, (performance.now() - from) / 1000 % length, w);
  };

  function items() {
    if (look === 0) return gallery.themes.map(t => ({...t, kind: 'theme', on: t.id === gallery.shown}));
    const scenes = gallery.scenes.filter(s => s.farewell === (look === 1))
      .map(s => ({...s, kind: 'scene', on: s.id === (look === 1 ? gallery.farewell : gallery.secretScene)}));
    if (look === 1) scenes.push({kind: 'none', id: '', title: 'Без анимации', about: 'Экран просто гаснет', on: gallery.farewell === ''});
    return scenes;
  }

  function hero(item) {
    const same = picked?.id === item.id && picked.kind === item.kind;
    picked = item;
    $('heroTitle').textContent = item.title;
    $('heroAbout').textContent = item.about || '';
    $('heroBadge').textContent = item.kind === 'theme' ? 'сейчас на экране' : item.farewell === false ? 'по секретному слову' : 'выбрано';
    $('heroBadge').hidden = !item.on;
    $('heroTheme').hidden = item.kind !== 'theme'; $('heroScene').hidden = item.kind !== 'scene';
    $('heroDelete').hidden = item.id === 'main';
    $('carouselIn').checked = !skipped.includes(item.id);
    $('carouselIn').closest('label').hidden = !Number($('carouselSeconds').value); // карусель выключена: галочка ни на что не влияет
    if (same) return;
    const mine = ++watching;
    $('heroImage').classList.toggle('dark', item.kind === 'none');
    if (item.kind === 'none') { $('heroImage').removeAttribute('src'); return; }
    $('heroScreen').animate([{opacity: .3, transform: 'scale(.97)'}, {opacity: 1, transform: 'none'}], {duration: 300, easing: 'ease-out'});
    animate($('heroImage'), player(item, 800), () => mine === watching);
  }

  async function choose(item, card) {
    try {
      if (item.kind === 'theme') {
        await openTheme(item.id);
        gallery.shown = item.id;
        if (connected) await sendNow(); // без экрана тема просто открывается
      } else if (look === 1) {
        await post('api/gallery', {action: 'farewell', value: item.id});
        gallery.farewell = item.id;
      } else {
        await post('api/gallery', {action: 'secret', value: item.id});
        gallery.secretScene = item.id;
      }
      hero({...item, on: true});
      for (const c of $('themeGrid').children) c.classList.toggle('shown', c === card);
    } catch (e) { fail(e); }
  }

  async function themes() {
    gallery = await (await send('api/gallery')).json();
    const list = items(), perPage = 6; // крупные карточки: тему должно быть видно без щелчка
    const cells = look === 0 ? list.length + 1 : list.length, pages = Math.max(1, Math.ceil(cells / perPage));
    themePage = Math.min(themePage, pages - 1);
    [...$('lookTabs').querySelectorAll('button')].forEach((b, n) => {
      b.classList.toggle('on', n === look);
      if (n === look) Object.assign(lookPill.style, {left: b.offsetLeft + 'px', top: b.offsetTop + 'px', width: b.offsetWidth + 'px', height: b.offsetHeight + 'px'});
    });
    $('lookHint').textContent = LOOKS[look][1];
    $('ownThemes').hidden = look !== 0;
    const cards = list.map(item => {
      const img = make('img', {alt: '', draggable: false});
      if (item.kind === 'theme') img.src = themeUrl(item.id, 360);
      if (item.kind === 'scene') img.src = sceneUrl(item.id, item.poster, 360);
      const card = make('button', {type: 'button', className: 'theme' + (item.on ? ' shown' : ''), title: item.about || item.title},
        make('div', {className: 'shot'}, item.kind === 'none' ? make('div', {className: 'off'}) : img), make('b', {textContent: item.title}));
      card.onclick = () => choose(item, card);
      if (item.kind !== 'none') {
        let over = 0;
        card.onpointerenter = () => { const mine = ++over; animate(img, player(item, 360), () => mine === over && card.isConnected); };
        card.onpointerleave = () => { over++; if (item.kind === 'scene') img.src = sceneUrl(item.id, item.poster, 360); };
      }
      return card;
    });
    if (look === 0) cards.push(make('button', {type: 'button', className: 'theme new', title: 'Копия выбранной темы, которую можно менять как угодно',
      onclick: async () => {
        try { await openTheme(await (await send('api/layouts?from=' + current, {method: 'POST'})).json()); open('editor'); } catch (e) { fail(e); }
      }}, make('span', {textContent: '+'}), make('b', {textContent: 'Своя тема'})));
    $('themeGrid').replaceChildren(...cards.slice(themePage * perPage, (themePage + 1) * perPage));
    cascade($('themeGrid').children);
    pager($('themePager'), themePage, pages, p => { themePage = p; themes().catch(fail); });
    hero(list.find(i => picked && i.id === picked.id) ?? list.find(i => i.on) ?? list[0]);
  }
  $('heroEdit').onclick = () => openTheme(picked.id).then(() => open('editor')).catch(fail);
  $('heroDelete').onclick = async () => {
    if (!confirm('Удалить тему «' + picked.title + '»?')) return;
    try { await send('api/layouts?id=' + encodeURIComponent(picked.id), {method: 'DELETE'}); picked = null; await openTheme('main'); await themes(); } catch (e) { fail(e); }
  };
  $('heroPlay').onclick = () => post('api/gallery', {action: 'play', value: picked.id}).then(() => done($('heroPlay'))).catch(fail);
  $('carouselIn').onchange = async e => {
    skipped = skipped.filter(id => id !== picked.id);
    if (!e.target.checked) skipped.push(picked.id);
    try { await post('api/settings', {carouselSkip: skipped}); } catch (err) { fail(err); }
  };

  // ── клавиши нампада и голос ──
  const PAD = [['NumLock', ''], ['Divide', '/'], ['Multiply', '*'], ['Subtract', '−'],
    ['Num7', '7'], ['Num8', '8'], ['Num9', '9'], ['Add', '+'],
    ['Num4', '4'], ['Num5', '5'], ['Num6', '6'], [null, ''],
    ['Num1', '1'], ['Num2', '2'], ['Num3', '3'], [null, ''],
    ['Num0', '0'], ['Decimal', ',']];
  let keys = {on:false, map:{}}, actions = [], chosen = null;
  async function control() {
    const s = await (await send('api/control')).json();
    keys = {on: s.keysOn, map: s.keys ?? {}};
    actions = [{value:'', title:'— ничего —'}, {value:'prev', title:'Предыдущая тема'}, {value:'next', title:'Следующая тема'}, {value:'light', title:'Подсветка вкл/выкл'},
      {value:'tv', title:'Экран и звук на телевизор'}, {value:'monitor', title:'Экран и звук на монитор'},
      ...(await (await send('api/layouts')).json()).map(t => ({value:'theme:' + t.id, title: t.title}))];
    $('keysOn').checked = keys.on;
    $('voiceMode').value = s.voiceMode;
    $('voiceKey').replaceChildren(...s.voiceKeys.map(k => new Option(k.title, k.value)));
    $('voiceKey').value = s.voiceKey;
    $('secretWord').value = s.secretWord; $('secretText').value = s.secretText;
    $('secretNote').textContent = s.secretNote ?? '';
    $('voiceKeyRow').hidden = s.voiceMode !== 'key';
    $('wakeRow').hidden = s.voiceMode !== 'always';
    $('wakeWord').value = s.wakeWord;
    $('voicePrograms').value = s.voicePrograms;
    voiceState(s);
    pad();
    if (s.busy?.length) fail(new Error('Эти клавиши заняты другой программой: ' + s.busy.join(', ')));
  }
  // Пока голос включён или качается модель, строка состояния обновляется сама.
  let voiceTimer;
  function voiceState(s) {
    $('voiceModel').hidden = s.voiceModel;
    $('voiceState').textContent = [s.voiceState, s.voiceLast && 'Услышано: ' + s.voiceLast].filter(Boolean).join('. ');
    clearTimeout(voiceTimer);
    if (s.voiceMode !== 'off' || s.voiceState)
      voiceTimer = setTimeout(async () => { try { voiceState(await (await send('api/control')).json()); } catch (e) { fail(e); } }, 2000);
  }
  $('voiceModel').onclick = async () => {
    try { voiceState(await (await post('api/voice/model', {})).json()); } catch (e) { fail(e); }
  };
  function pad() {
    $('numpad').replaceChildren(...PAD.map(([key, cap]) => {
      if (key === null) return make('span');
      if (key === 'NumLock') return make('button', {textContent:'Num', disabled:true});
      const action = actions.find(a => a.value && a.value === keys.map[key]);
      const b = make('button', {className: (key === chosen ? 'sel' : '') + (key === 'Num0' ? ' wide' : '')},
        make('b', {textContent: cap}));
      if (action) b.append(make('small', {textContent: action.title}));
      b.onclick = () => {
        chosen = key; pad();
        $('keyRow').hidden = false; $('keyName').textContent = 'Клавиша ' + cap;
        $('keyAction').replaceChildren(...actions.map(a => new Option(a.title, a.value)));
        $('keyAction').value = keys.map[key] ?? '';
      };
      return b;
    }));
  }
  const change = async body => {
    try { await post('api/control', body); $('error').textContent = ''; await control(); } catch (e) { fail(e); }
  };
  $('keysOn').onchange = e => change({keysOn: e.target.checked});
  $('keyAction').onchange = e => {
    const map = {...keys.map};
    if (e.target.value) map[chosen] = e.target.value; else delete map[chosen];
    change({keys: map});
  };
  for (const id of ['voiceMode', 'voiceKey', 'wakeWord', 'secretWord', 'secretText', 'voicePrograms'])
    $(id).onchange = e => change({[id]: e.target.value});
  function tvShow(t) {
    $('tvKey').value = ''; $('tvKey').type = 'password'; delete $('tvKey').dataset.saved; $('tvKey').placeholder = t.hasKey ? 'ключ сохранён' : '';
    const known = t.inputs.map(i => new Option(i.title + (i.connected ? ' · подключён' : ''), i.port));
    if (t.tvHdmi && !t.inputs.some(i => i.port === t.tvHdmi)) known.push(new Option('HDMI ' + t.tvHdmi, t.tvHdmi));
    $('tvHdmi').replaceChildren(new Option('не менять', 0), ...known);
    $('tvHdmi').value = t.tvHdmi;
    $('tvState').textContent = t.error ? [t.model, t.error].filter(Boolean).join('. ')
      : t.model + (t.power === 'active' ? ' включён' : ' в режиме ожидания') + '. Связь есть.';
  }
  const tv = async body => {
    $('tvState').textContent = 'Спрашиваю телевизор…';
    try { tvShow(await (await (body ? post('api/tv', body) : send('api/tv'))).json()); } catch (e) { fail(e); }
  };
  $('tvKey').onchange = e => tv({key: e.target.value});
  // Глазик: показывает вписанный или сохранённый ключ, повторное нажатие прячет.
  $('tvEye').onclick = async () => {
    const box = $('tvKey'), show = box.type === 'password';
    try {
      if (show && !box.value) { box.value = (await (await send('api/tv/key')).json()).key; box.dataset.saved = '1'; }
      if (!show && box.dataset.saved) { box.value = ''; delete box.dataset.saved; }
      box.type = show ? 'text' : 'password';
    } catch (e) { fail(e); }
  };
  $('tvHdmi').onchange = e => tv({hdmi: +e.target.value});
  $('tvCheck').onclick = () => tv();
  $('voiceTry').onchange = async e => {
    try {
      const r = await (await post('api/voice', {text: e.target.value})).json();
      $('voiceHeard').textContent = r.understood ? 'Понял: ' + r.understood : 'Не понял эту фразу';
    } catch (err) { fail(err); }
  };
})();
