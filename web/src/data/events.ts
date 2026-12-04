import type { Schedule } from '../lib/schedule';

export interface GameEvent {
  id: string;
  type: 'pvp' | 'boss' | 'event';
  icon: string;
  name: string;
  en: string;
  note: string;
  schedule: Schedule;
  /** false = für EU noch nicht bestätigt (siehe docs/PLAN.md). */
  confirmed: boolean;
}

// Riss und Artefakt-Belagerung wie in der App (ScheduleEntry.Builtins). Die Abyss-Bosse mit festen Zeiten
// (Reshanta-Weltbosse, Belagerungsboss Nahma) kommen aus den Spieldaten (lib/timeline-data.ts), nicht von hier.
export const EVENTS: GameEvent[] = [
  {
    id: 'rift', type: 'pvp', icon: 'portal', name: 'Raum-Zeit-Riss', en: 'Spacetime Rift',
    note: 'Das Portal ist ca. 10 Min. offen, das Event dauert ca. 1 Std. Über den Riss kommst du auf die andere Fraktionsseite.',
    schedule: { kind: 'cycle', base: '02:00', everyMinutes: 180, openMinutes: 10 }, confirmed: true,
  },
  {
    id: 'beritra', type: 'boss', icon: 'flame', name: 'Beritra-Luftangriff', en: 'Beritra Air Raid',
    note: 'Stündlich zur halben Stunde. Schlüssel gibt es einmal am Tag.',
    schedule: { kind: 'cycle', base: '00:30', everyMinutes: 60, openMinutes: 5 }, confirmed: false,
  },
  {
    id: 'shugo', type: 'event', icon: 'coins', name: 'Shugofesta', en: 'Shugo Festival',
    note: '9 Minispiele, Eintritt nur 3 Min. ab der vollen Stunde. Lohnt sich erst mit Level 45, die Schlüssel gibt es nur täglich.',
    schedule: { kind: 'cycle', base: '00:00', everyMinutes: 60, openMinutes: 3 }, confirmed: true,
  },
  {
    id: 'artifact_siege', type: 'pvp', icon: 'siege', name: 'Abyss-Eroberung', en: 'Artifact Siege',
    note: 'Chaotische Untere Ebene von Reshanta, ab Level 45. Jedes gehaltene Artefakt gibt einen Korridor.',
    schedule: { kind: 'weekly', days: [1, 4, 6], at: '21:00', openMinutes: 30 }, confirmed: true,
  },
];
