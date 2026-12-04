// Namen für die Konto-Seite (Bosse, Dungeons, Klassen), beim Bauen aus den Spieldaten erzeugt (/data/namen.json).
import type { APIRoute } from 'astro';
import fs from 'node:fs';
import path from 'node:path';
import { t } from '../../i18n';

const ROOT = path.resolve(process.cwd(), '../AetherDPS.Engine/GameData');
const read = <T>(file: string): T => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));

// Wie ClassVisuals in der App (Farbe, Bild in /gen/classes)
const CLASSES: Record<number, [string, string, string]> = {
  11: ['GLADIATOR', 'gladiator', '#4FC1C9'], 12: ['TEMPLAR', 'templar', '#5B8DEF'], 13: ['ASSASSIN', 'assassin', '#B3CF3F'],
  14: ['RANGER', 'ranger', '#2BA88F'], 15: ['SORCERER', 'sorcerer', '#A15CE0'], 16: ['ELEMENTALIST', 'elementalist', '#D65CC8'],
  17: ['CLERIC', 'cleric', '#EFE3B0'], 18: ['CHANTER', 'chanter', '#E08A3C'], 19: ['FIGHTER', 'brawler', '#D64545'],
};

export const GET: APIRoute = () => {
  const npcs = read<Record<string, { name: string; isBoss?: boolean }>>('de/npcs.json');
  const ui = read<{ classes: Record<string, string>; dungeon: { difficulty: Record<string, string> } }>('de/ui.json');
  const dungeons = read<Record<string, { name: string; difficulty?: string }>>('en/dungeons.json');
  const bosses = Object.fromEntries(Object.entries(npcs).filter(([, n]) => n.isBoss).map(([id, n]) => [id, n.name]));
  const classes = Object.fromEntries(Object.entries(CLASSES).map(([id, [key, icon, color]]) => [id, { name: ui.classes[key] ?? key, icon, color }]));
  const diff = ui.dungeon.difficulty ?? {};
  const dungeonNames: Record<string, string> = Object.fromEntries(Object.entries(dungeons).map(([id, d]) => [id, d.difficulty && diff[d.difficulty] ? `${d.name} (${diff[d.difficulty]})` : d.name]));
  // Tägliche Dungeons und Albtraum fehlen in dungeons.json (wie GameText in der App: names in dungeon_categories.json)
  const categories = read<{ names?: Record<string, { de?: string; en?: string }>; conquest?: number[] }>('dungeon_categories.json');
  for (const [id, n] of Object.entries(categories.names ?? {})) dungeonNames[id] ??= n.de ?? n.en ?? id;
  // Zweiter Reiter einer Expedition im Spiel: „Eroberung“ (Conquest), der erste heißt „Erkundung“
  for (const id of categories.conquest ?? []) if (dungeonNames[id]) dungeonNames[id] = `${dungeonNames[id]} (${t('account.conquest')})`;
  return new Response(JSON.stringify({ bosses, classes, dungeons: dungeonNames }), { headers: { 'content-type': 'application/json' } });
};
