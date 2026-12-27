'use strict';
// Конструктор: готовые блоки «подпись + значение (+ полоска)». Перетаскиваются на предпросмотр
// или добавляются щелчком; части блока двигаются вместе (с Alt — по одной).
const BLOCKS = [
  ['Процессор', '#22d3ee', [
    ['Загрузка', 'Cpu_Freq', 'bar'], ['Температура', 'Cpu_Temp'], ['Частота, МГц', 'Cpu_Clock'],
    ['Мощность, Вт', 'Cpu_Power'], ['Занято ядер', 'Cores_Busy']]],
  ['Видеокарта', '#e879f9', [
    ['Загрузка', 'Gpu_Load', 'bar'], ['Температура', 'GPU_Temp'], ['Видеопамять', 'Vram_Used'],
    ['Мощность, Вт', 'Gpu_Power'], ['Вентилятор', 'Gpu_Fan']]],
  ['Память и диски', '#fbbf24', [
    ['Память', 'Memory_Load', 'bar'], ['Занято', 'Memory_Used'], ['Свободно', 'Memory_Available'],
    ['Диск: занято', 'Disk_Load', 'bar'], ['Диск C: свободно', 'Disk_C'], ['Диск D: свободно', 'Disk_D']]],
  ['Вентиляторы', '#4ade80', [1, 2, 3, 4, 5, 6].map(i => ['Вентилятор ' + i, 'Fan_' + i])],
  ['Прочее', '#ffffff', [
    ['Время', 'time'], ['Дата', 'date'], ['Приём, МБ/с', 'Net_Down'], ['Отдача, МБ/с', 'Net_Up'],
    ['Кадры в секунду', 'Fps']]],
];

function addBlock([label, data, bar], color, x, y) {
  const group = 'g' + Date.now().toString(36);
  const width = data === 'date' || data === 'time' ? 300 : 240;
  x = Math.max(0, Math.min(Math.round(x), layout.width - width));
  y = Math.max(0, Math.min(Math.round(y), layout.height - 140));
  layout.widgets.push(
    {type:'text', x, y, w:width, h:34, options:{text:label.toUpperCase(), size:22, color, group}},
    {type:'value', x, y:y + 34, w:width, h:81, options:{data, size:56, color:'#ffffff', group}});
  if (bar) layout.widgets.push({type:'bar', x, y:y + 122, w:width - 20, h:14, options:{data, color, group}});
  selected = layout.widgets.length - (bar ? 2 : 1); draw(); select(selected); save();
}

(() => {
  const root = document.getElementById('blocks');
  let dragged;
  for (const [title, color, items] of BLOCKS) {
    const name = document.createElement('p'); name.className = 'hint'; name.textContent = title;
    const row = document.createElement('div'); row.className = 'row';
    for (const item of items) {
      const b = document.createElement('button');
      b.type = 'button'; b.textContent = item[0]; b.draggable = true; b.className = 'chip';
      b.style.borderLeftColor = color;
      b.onclick = () => addBlock(item, color, (layout.width - 240) / 2, (layout.height - 140) / 2);
      b.ondragstart = e => { dragged = [item, color]; e.dataTransfer.setData('text/plain', item[0]); };
      b.ondragend = () => dragged = null;
      row.append(b);
    }
    root.append(name, row);
  }
  const stage = document.getElementById('stage');
  stage.ondragover = e => { if (dragged) e.preventDefault(); };
  stage.ondrop = e => {
    if (!dragged) return;
    e.preventDefault();
    const rect = stage.getBoundingClientRect(), scale = layout.width / rect.width;
    addBlock(dragged[0], dragged[1], (e.clientX - rect.left) * scale - 100, (e.clientY - rect.top) * scale - 40);
  };
})();
