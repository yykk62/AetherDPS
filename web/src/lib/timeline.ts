// Zeichnet die Zeitleisten (components/Timeline.astro) im Browser: Achse, Termine, Jetzt-Nadel, Countdown.
import { countdown, occurrences, type Schedule } from './schedule';
import { t } from '../i18n';

const HOUR = 3_600_000;
const DAY = 24 * HOUR;
const time = new Intl.DateTimeFormat('de-DE', { hour: '2-digit', minute: '2-digit' });
const weekday = new Intl.DateTimeFormat('de-DE', { weekday: 'short' });
const weekdayLong = new Intl.DateTimeFormat('de-DE', { weekday: 'long' });

function startOfDay(ms: number) {
  const d = new Date(ms);
  d.setHours(0, 0, 0, 0);
  return d.getTime();
}

/** „heute 21:30 Uhr“, „morgen …“, „Samstag …“. */
export function dayAndTime(ms: number, now = Date.now()) {
  const diff = Math.round((startOfDay(ms) - startOfDay(now)) / DAY);
  const day = diff === 0 ? t('common.today') : diff === 1 ? t('common.tomorrow') : weekdayLong.format(ms);
  return `${day} ${time.format(ms)} ${t('common.oclock')}`;
}

/** Dauer in Worten: „in 42 Min.“, „in 3 Std. 5 Min.“, „in 2 Tagen“. */
export function untilText(ms: number) {
  const min = Math.max(0, Math.round(ms / 60_000));
  if (min < 1) return t('common.now');
  if (min < 60) return t('common.inMin', min);
  const h = Math.floor(min / 60);
  if (h < 24) return min % 60 ? t('common.inHourMin', h, min % 60) : t('common.inHour', h);
  if (h < 48) return t('common.inHour', h);
  return t('common.inDays', Math.round(h / 24));
}

/** Countdown mit Einheit: „42:10 Min.“, „3:05:10 Std.“ */
export function clock(ms: number) {
  const c = countdown(ms, t('common.days'));
  return `${c} ${ms < HOUR ? t('common.min') : t('common.hours')}`;
}

interface Row {
  el: HTMLElement;
  schedule: Schedule;
  track: HTMLElement;
  at: HTMLElement;
  left: HTMLElement;
}

function mount(root: HTMLElement) {
  const limit = Number(root.dataset.limit) || Infinity;
  const list = root.querySelector<HTMLElement>('.tl-rows')!;
  const axis = root.querySelector<HTMLElement>('.tl-axis')!;
  const rows: Row[] = [...root.querySelectorAll<HTMLElement>('.tl-row')].map((el) => ({
    el,
    schedule: JSON.parse(el.dataset.schedule!),
    track: el.querySelector('.tl-track')!,
    at: el.querySelector('.tl-at')!,
    left: el.querySelector('.tl-left')!,
  }));
  const needleLabel = Object.assign(document.createElement('div'), { className: 'needle-label' });
  needleLabel.textContent = t('timer.now');
  axis.append(needleLabel);

  let mode = root.dataset.mode as 'day' | 'week';
  for (const b of root.querySelectorAll<HTMLButtonElement>('.tl-bar [data-mode]'))
    b.addEventListener('click', () => {
      mode = b.dataset.mode as 'day' | 'week';
      root.dataset.mode = mode;
      for (const x of root.querySelectorAll('.tl-bar [data-mode]')) x.setAttribute('aria-pressed', String(x === b));
      draw();
    });

  const range = (now: number) => {
    if (mode === 'week') {
      const from = startOfDay(now);
      return { from, to: from + 7 * DAY };
    }
    // eine Stunde zurück, elf nach vorn, auf die Viertelstunde gerundet
    const from = Math.floor((now - HOUR) / (HOUR / 4)) * (HOUR / 4);
    return { from, to: from + 12 * HOUR };
  };

  function axisTicks(from: number, to: number, width: number) {
    axis.replaceChildren(needleLabel);
    const pos = (ms: number) => `${((ms - from) / (to - from)) * 100}%`;
    if (mode === 'week') {
      for (let d = from; d < to; d += DAY) {
        const label = Object.assign(document.createElement('span'), { className: 'tick-label day' });
        label.style.left = `calc(${pos(d + DAY / 2)})`;
        label.textContent = d === from ? t('common.today') : weekday.format(d);
        axis.append(label);
      }
      return;
    }
    const step = width < 420 ? 3 : width < 700 ? 2 : 1;
    const first = Math.ceil(from / HOUR) * HOUR;
    const nowX = ((Date.now() - from) / (to - from)) * width;
    for (let h = first; h < to; h += HOUR) {
      const hour = new Date(h).getHours();
      if (hour % step && hour !== 0) continue;
      if (Math.abs(((h - from) / (to - from)) * width - nowX) < 34) continue; // Platz für „jetzt“
      const label = Object.assign(document.createElement('span'), { className: `tick-label${hour === 0 ? ' day' : ''}` });
      label.style.left = pos(h);
      label.textContent = hour === 0 ? weekday.format(h) : `${hour}`;
      axis.append(label);
    }
  }

  function trackLines(track: HTMLElement, from: number, to: number) {
    const frag = document.createDocumentFragment();
    const span = to - from;
    const step = mode === 'week' ? DAY : HOUR;
    for (let x = Math.ceil(from / step) * step; x < to; x += step) {
      const major = mode === 'week' || new Date(x).getHours() === 0;
      const tick = Object.assign(document.createElement('span'), { className: `tick${major ? ' major' : ''}` });
      tick.style.left = `${((x - from) / span) * 100}%`;
      frag.append(tick);
    }
    return frag;
  }

  function draw() {
    const now = Date.now();
    const { from, to } = range(now);
    const span = to - from;
    const visible = rows.find((r) => !r.el.hidden) ?? rows[0];
    const width = visible?.track.clientWidth || 600;
    axisTicks(from, to, width);
    for (const r of rows) {
      const open = (r.schedule.openMinutes ?? 0) * 60_000;
      const marks = occurrences(r.schedule, from - open, to);
      r.track.replaceChildren(trackLines(r.track, from, to));
      const needle = Object.assign(document.createElement('span'), { className: 'needle' });
      needle.style.left = `${((now - from) / span) * 100}%`;
      r.track.append(needle);
      let lastLabel = -Infinity;
      const nowX = ((now - from) / span) * width;
      const narrow = width < 520;
      let labelled = 0;
      for (const at of marks) {
        const start = Math.max(at, from);
        const end = Math.min(at + Math.max(open, 60_000), to);
        if (end <= from) continue;
        const mark = Object.assign(document.createElement('span'), { className: 'mark' });
        if (at + open < now && at < now) mark.classList.add('past');
        if (at <= now && now < at + open) mark.classList.add('on');
        mark.style.left = `${((start - from) / span) * 100}%`;
        mark.style.width = `${((end - start) / span) * 100}%`;
        mark.title = `${dayAndTime(at, now)}`;
        r.track.append(mark);
        // Uhrzeit über dem Termin, wenn genug Platz ist (nicht in der Wochenansicht)
        const x = ((at - from) / span) * width;
        // Uhrzeiten nur für kommende Termine, nicht unter der Nadel; schmal nur der nächste
        const room = x - lastLabel > 52 && Math.abs(x - nowX) > 24 && (!narrow || labelled < 1) && (narrow || marks.length * 52 < width * 1.6);
        if (mode === 'day' && at >= now && room) {
          labelled++;
          const label = Object.assign(document.createElement('span'), { className: 'mark-label' });
          label.style.left = `${((at - from) / span) * 100}%`;
          label.textContent = time.format(at);
          r.track.append(label);
          lastLabel = x;
        }
      }
    }
    // Liegt der nächste Termin hinter dem Ende der Spur, steht er als Randmarke am Ende
    for (const r of rows) {
      const n = occurrences(r.schedule, to, to + 8 * DAY)[0];
      if (n !== undefined && !occurrences(r.schedule, now, to).length)
        r.track.append(Object.assign(document.createElement('span'), { className: 'edge', textContent: `→ ${dayAndTime(n, now).replace(` ${t('common.oclock')}`, '')}` }));
    }
    needleLabel.style.left = `${((now - from) / span) * 100}%`;
    tick();
  }

  function tick() {
    const now = Date.now();
    const order: { el: HTMLElement; key: number }[] = [];
    for (const r of rows) {
      const open = (r.schedule.openMinutes ?? 0) * 60_000;
      const next = occurrences(r.schedule, now - open, now + 8 * DAY)[0];
      if (next === undefined) continue;
      const live = next <= now;
      r.el.classList.toggle('live', live);
      if (live) {
        r.at.textContent = t('timer.running');
        r.left.textContent = t('timer.until', clock(next + open - now));
      } else {
        r.at.textContent = dayAndTime(next, now);
        r.left.textContent = next - now < DAY ? clock(next - now) : untilText(next - now);
      }
      order.push({ el: r.el, key: live ? -1 : next });
    }
    order.sort((a, b) => a.key - b.key);
    order.forEach((o, i) => (o.el.hidden = i >= limit));
    const current = [...list.querySelectorAll<HTMLElement>('.tl-row')];
    if (order.some((o, i) => o.el !== current[i])) {
      list.prepend(...order.map((o) => o.el));
      draw();
    }
  }

  draw();
  let seconds = 0;
  setInterval(() => (++seconds % 30 ? tick() : draw()), 1000);
  new ResizeObserver(() => draw()).observe(list);
}

export function mountTimelines() {
  document.querySelectorAll<HTMLElement>('.tl').forEach(mount);
}
