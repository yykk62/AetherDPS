// Aufgaben der Checkliste, abgestimmt mit der Checkliste in der App.
// who: 'all' = jeder Charakter, 'main' = nur der Main. count = wie oft, label = Hinweis statt Zähler.

export interface Task {
  id: string;
  icon: string;
  name: string;
  en: string;
  who: 'all' | 'main';
  count?: number;
  label?: string;
}

export interface Recharge { icon: string; name: string; en: string; amount: string; who: 'all' | 'main'; note?: string }

export const DAILY: Task[] = [
  { id: 'duty', icon: 'checklist', name: 'Pflicht-Quests', en: 'Duty Quests', who: 'main', count: 5 },
  { id: 'fieldboss', icon: 'dragon', name: 'Feldbosse', en: 'Field Bosses', who: 'main', count: 2 },
];

export const WEEKLY: Task[] = [
  { id: 'daily_dungeon', icon: 'castle', name: 'Täglicher Dungeon', en: 'Daily Dungeon', who: 'main', count: 14 },
  { id: 'ascension', icon: 'levelup', name: 'Aszensionsritus', en: 'Ascension Trial', who: 'all', count: 3 },
  { id: 'battlefield', icon: 'swords', name: 'Schlachtfeld', en: 'Battlefield', who: 'all', count: 3 },
  { id: 'sanctuary', icon: 'shield', name: 'Weihstätte', en: 'Sanctuary', who: 'all', count: 1 },
  { id: 'pve_commands', icon: 'chest', name: 'PvE-Händler-Aufträge', en: 'Commands (PvE)', who: 'main', count: 12 },
  { id: 'pvp_commands', icon: 'siege', name: 'PvP-Händler-Aufträge', en: 'Abyss Commands (PvP)', who: 'main', count: 20 },
  { id: 'morph', icon: 'energy', name: 'Konvertierung Energie', en: 'Substance Morph', who: 'all', label: '20/4' },
  { id: 'pass_energy', icon: 'gem', name: 'Pass-Energie', en: 'Pass Energy', who: 'all', label: '20/4' },
  { id: 'pass_exp', icon: 'levelcap', name: 'Pass-EXP', en: 'Daeva Pass EXP', who: 'all', label: 'max.' },
];

export const RECHARGES: Recharge[] = [
  { icon: 'energy', name: 'Expedition und Transzendenz', en: 'Expedition / Transcendence', amount: '15 Energie alle 3 Std.', who: 'all', note: 'Stapelt 4–7 Tage, dann läuft sie über.' },
  { icon: 'skull', name: 'Alptraum', en: 'Nightmare', amount: '2 Tickets am Tag', who: 'all' },
  { icon: 'coins', name: 'Shugofesta', en: 'Shugo Festival', amount: '3 Schlüssel am Tag', who: 'main' },
  { icon: 'flame', name: 'Beritra', en: 'Beritra', amount: '1 Schlüssel am Tag', who: 'main' },
  { icon: 'abyss', name: 'Abyss-Artefakt', en: 'Abyss Artifact', amount: '0–3 Korridore', who: 'all', note: 'Ein Korridor je gehaltenem Artefakt.' },
];
