// Kartendaten für Pets, Feldbosse und die Karten-Seite, beim Bauen als statische Datei erzeugt (/data/welt.json).
// Nur Spieldaten (Kacheln, Spawnpunkte, Bosse), nichts über Spieler.
import type { APIRoute } from 'astro';
import { bossPixel, fieldBosses, mapDefs, mapKeyOf, petSpawns } from '../../lib/gamedata';

export const GET: APIRoute = () => {
  const bosses: Record<string, { slot: number; name: string; x: number; y: number }[]> = {};
  for (const m of fieldBosses()) {
    const key = mapKeyOf(m.key);
    if (!key) continue;
    for (const b of m.bosses) {
      const p = bossPixel(m.key, b);
      if (p) (bosses[key] ??= []).push({ slot: b.slot, name: b.name, x: p[0], y: p[1] });
    }
  }
  return new Response(JSON.stringify({ maps: mapDefs(), pets: petSpawns(), bosses }), {
    headers: { 'content-type': 'application/json' },
  });
};
