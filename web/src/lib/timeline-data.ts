// Zeilen der Zeitleiste (Timer-Seite und Startseite), beim Bauen aus Events, Spieldaten und Resets zusammengesetzt.
import { EVENTS } from '../data/events';
import { fieldBosses } from './gamedata';
import { DAILY_RESET, WEEKLY_RESET, describe, type Schedule } from './schedule';
import { t } from '../i18n';

export interface TimelineRow {
  id: string;
  icon: string;
  name: string;
  /** Erklärung beim Aufklappen. */
  note: string;
  /** Ort oder Englischer Name, klein unter dem Namen. */
  sub?: string;
  schedule: Schedule;
  confirmed: boolean;
  group: 'event' | 'boss' | 'reset';
}

/** Abyss-Bosse mit fester Zeit, je Zeitplan zu einer Zeile zusammengefasst. */
function abyssRows(): TimelineRow[] {
  const groups = new Map<string, { schedule: Schedule; names: Map<string, number>; where: Set<string> }>();
  for (const m of fieldBosses())
    for (const b of m.bosses) {
      if (!b.fixed) continue;
      const key = JSON.stringify(b.fixed);
      const g = groups.get(key) ?? { schedule: b.fixed, names: new Map(), where: new Set() };
      g.names.set(b.name, (g.names.get(b.name) ?? 0) + 1);
      g.where.add(m.name.replace(/^Chaotische (\w+) Ebene von Reshanta$/, '$1 Ebene'));
      groups.set(key, g);
    }
  return [...groups.values()].map((g, i) => {
    const names = [...g.names.keys()];
    const list = [...g.names].map(([n, c]) => (c > 1 ? `${n} (${c}×)` : n)).join(', ');
    return {
      id: `abyss_${i}`,
      icon: names.length > 2 ? 'crown' : 'skull',
      // „Wächtergott Nahma“ statt „Wächtergott Nahma / Wütender Wächtergott Nahma“
      name: names.length > 2 ? t('timer.worldBosses') : names.reduce((a, b) => (b.includes(a) ? a : a.includes(b) ? b : `${a} / ${b}`)),
      sub: [...g.where].join(' und '),
      note: `${list}. ${t('timer.fromGameData')}`,
      schedule: g.schedule,
      confirmed: true,
      group: 'boss',
    };
  });
}

export function timelineRows(): TimelineRow[] {
  return [
    ...EVENTS.map((e): TimelineRow => ({
      id: e.id, icon: e.icon, name: e.name, sub: e.en, note: e.note, schedule: e.schedule, confirmed: e.confirmed,
      group: e.type === 'boss' ? 'boss' : 'event',
    })),
    ...abyssRows(),
    { id: 'daily_reset', icon: 'sun', name: t('timer.dailyReset'), note: t('timer.resetNote'), schedule: DAILY_RESET, confirmed: true, group: 'reset' },
    { id: 'weekly_reset', icon: 'weekly', name: t('timer.weeklyReset'), note: t('timer.weeklyResetNote'), schedule: WEEKLY_RESET, confirmed: false, group: 'reset' },
  ];
}

export { describe };
