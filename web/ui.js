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
    if (name === 'themes') themes().catch(fail);
    if (name === 'control') control().catch(fail);
    if (name === 'editor') onScreen();
    mark();
    if (name !== 'themes') cascade(document.querySelectorAll(`#page-${name} .card`));
  }
  document.querySelectorAll('#nav button').forEach(b => b.onclick = () => open(b.dataset.page));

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

  // ── темы ──
  let themePage = 0;
  async function themes() {
    const list = await (await send('api/layouts')).json();
    const perPage = innerWidth <= 1150 ? 6 : 8, pages = Math.ceil(list.length / perPage);
    themePage = Math.min(themePage, pages - 1);
    $('themeGrid').replaceChildren(...list.slice(themePage * perPage, (themePage + 1) * perPage).map(t => {
      const check = make('input', {type:'checkbox', checked: !skipped.includes(t.id)});
      check.onchange = async () => {
        skipped = skipped.filter(id => id !== t.id);
        if (!check.checked) skipped.push(t.id);
        try { await post('api/settings', {carouselSkip: skipped}); } catch (e) { fail(e); }
      };
      const img = make('img', {src: 'preview.png?id=' + encodeURIComponent(t.id), alt: t.title,
        onclick: () => openTheme(t.id).then(() => open('editor')).catch(fail)});
      return make('div', {className: 'theme' + (t.id === current ? ' shown' : '')}, img, make('label', {}, check, t.title));
    }));
    cascade($('themeGrid').children);
    pager($('themePager'), themePage, pages, p => { themePage = p; themes().catch(fail); });
  }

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
    actions = [{value:'', title:'— ничего —'}, {value:'next', title:'Следующая тема'}, {value:'light', title:'Подсветка вкл/выкл'},
      ...(await (await send('api/layouts')).json()).map(t => ({value:'theme:' + t.id, title: t.title}))];
    $('keysOn').checked = keys.on;
    $('voiceMode').value = s.voiceMode;
    $('voiceKey').replaceChildren(...s.voiceKeys.map(k => new Option(k.title, k.value)));
    $('voiceKey').value = s.voiceKey;
    $('secretWord').value = s.secretWord; $('secretText').value = s.secretText;
    $('voiceKeyRow').hidden = s.voiceMode !== 'key';
    pad();
    if (s.busy?.length) fail(new Error('Эти клавиши заняты другой программой: ' + s.busy.join(', ')));
  }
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
  for (const id of ['voiceMode', 'voiceKey', 'secretWord', 'secretText'])
    $(id).onchange = e => change({[id]: e.target.value});
  $('voiceTry').onchange = async e => {
    try {
      const r = await (await post('api/voice', {text: e.target.value})).json();
      $('voiceHeard').textContent = r.understood ? 'Понял: ' + r.understood : 'Не понял эту фразу';
    } catch (err) { fail(err); }
  };
})();
