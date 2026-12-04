// Liest die Spieldaten der App (AetherDPS.Engine/GameData) beim Bauen der Seite. Eine Quelle für App und Webseite.
import fs from 'node:fs';
import path from 'node:path';
import type { Schedule } from './schedule';

const ROOT = path.resolve(process.cwd(), '../AetherDPS.Engine/GameData');
const read = <T>(file: string): T => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));

type Names = Record<string, string>;
const npcs = read<Record<string, { name: string }>>('de/npcs.json');
export const npcName = (id: number | string) => npcs[String(id)]?.name ?? `#${id}`;

export interface FieldBoss { slot: number; npc: number; name: string; x: number; y: number; respawn?: number; fixed?: Schedule }
export interface FieldBossMap { id: number; key: string; name: string; bosses: FieldBoss[] }

interface RawBoss { slot: number; npc: number; x: number; y: number; respawn?: number | null; fixed?: Schedule }

export function fieldBosses(): FieldBossMap[] {
  const raw = read<{ maps: { map: number; key: string; names: Names; bosses: RawBoss[] }[] }>('field_bosses.json');
  return raw.maps.map((m) => ({
    id: m.map,
    key: m.key,
    name: m.names.de ?? m.names.en,
    bosses: m.bosses.map((b) => ({
      slot: b.slot,
      npc: b.npc,
      name: npcName(b.npc),
      x: b.x,
      y: b.y,
      respawn: b.respawn ?? undefined,
      fixed: b.fixed,
    })),
  }));
}

/** Gattungen wie im Spiel (Cognia, Fera …) mit den Farben aus der App. */
export const PET_CATEGORIES: Record<string, { name: string; color: string }> = {
  Intellect: { name: 'Cognia', color: '#4f9ce8' },
  Feral: { name: 'Fera', color: '#e8894f' },
  Nature: { name: 'Natura', color: '#5cc26a' },
  Trans: { name: 'Varia', color: '#a77be8' },
  Special: { name: 'Specia', color: '#e0c04a' },
};

export interface Pet { id: number; name: string; category: string; group: string; groups: string[]; regions: string[]; monsters: string[] }

const GROUP_NAMES: Record<string, string> = { verteron: 'Verteron', altgard: 'Altgard', abyss: 'Abyss' };

export function pets(): Pet[] {
  const raw = read<{ pets: Record<string, { category: string; names: Names }>; monsters: Record<string, number> }>('pets/pets.json');
  const regions = read<{ groups: { id: string; regions: { names: Names; pets: number[] }[] }[] }>('pets/regions.json');
  const where = new Map<number, { group: string; groups: Set<string>; regions: Set<string> }>();
  for (const g of regions.groups)
    for (const r of g.regions)
      for (const p of r.pets) {
        const e = where.get(p) ?? { group: GROUP_NAMES[g.id] ?? g.id, groups: new Set<string>(), regions: new Set<string>() };
        e.groups.add(g.id);
        e.regions.add(r.names.de ?? r.names.en);
        where.set(p, e);
      }
  const monsters = new Map<number, Set<string>>();
  for (const [npc, pet] of Object.entries(raw.monsters)) {
    const set = monsters.get(pet) ?? new Set<string>();
    set.add(npcName(npc));
    monsters.set(pet, set);
  }
  return Object.entries(raw.pets)
    .map(([id, p]) => ({
      id: +id,
      name: (p.names.de ?? p.names.en).replace(/^Pet[:：]\s*/, ''),
      category: p.category,
      group: where.get(+id)?.group ?? '',
      groups: [...(where.get(+id)?.groups ?? [])],
      regions: [...(where.get(+id)?.regions ?? [])],
      monsters: [...(monsters.get(+id) ?? [])].filter((n) => !n.startsWith('#')).slice(0, 8),
    }))
    .sort((a, b) => a.name.localeCompare(b.name, 'de'));
}

/** EU-Server aus servers.json: 13xx Elyos, 23xx Asmodier (wie in der App). */
export function euServers(): { elyos: { id: number; name: string }[]; asmodian: { id: number; name: string }[] } {
  const raw = read<{ servers: Record<string, Names> }>('servers.json').servers;
  const list = (prefix: string) =>
    Object.entries(raw)
      .filter(([id]) => id.length === 4 && id.startsWith(prefix))
      .map(([id, n]) => ({ id: Number(id), name: n.de ?? n.en }))
      .sort((a, b) => a.name.localeCompare(b.name, 'de'));
  return { elyos: list('13'), asmodian: list('23') };
}

// ---------- Karten ----------

/** Fraktion je Karte: Verteron gehört den Elyos, Altgard den Asmodiern, der Abyss beiden. */
export const MAP_FACTION: Record<string, 'elyos' | 'asmodian' | 'abyss'> = { verteron: 'elyos', altgard: 'asmodian', abyss: 'abyss' };

export interface MapDef { key: string; name: string; tile: number; grid: number; tiles: [number, number][] }
interface RawMap { title: string; table: string; tile: number; grid: number; scale: number; offsetX: number; offsetY: number }

const rawMaps = () => read<{ maps: Record<string, RawMap> }>('pets/maps.json').maps;
const TILES = path.resolve(process.cwd(), '../AetherDPS.App/Assets/maps');

/** Karten mit Kacheln (Assets/maps/<key>/<Spalte>_<Zeile>.jpg) wie in der App (PetMapView). */
export function mapDefs(): MapDef[] {
  return Object.entries(rawMaps()).map(([key, m]) => ({
    key,
    name: key === 'abyss' ? 'Chaotische Untere Ebene von Reshanta' : m.title,
    tile: m.tile,
    grid: m.grid,
    tiles: fs.readdirSync(path.join(TILES, key))
      .map((f) => /^(\d+)_(\d+)\.jpg$/.exec(f))
      .filter((x): x is RegExpExecArray => !!x)
      .map((x) => [+x[1], +x[2]] as [number, number]),
  }));
}

/** Weltkoordinaten → Pixel der Karte (px = Offset + Scale · Welt, wie PetMap.ToPixel). */
function toPixel(m: RawMap, x: number, y: number): [number, number] {
  return [Math.round(m.offsetX + m.scale * x), Math.round(m.offsetY + m.scale * y)];
}

/** Karte (Schlüssel) zu einer Feldboss-Karte, über die Kartentabelle (z. B. World_L_A → verteron). */
export function mapKeyOf(fieldBossKey: string): string | undefined {
  return Object.entries(rawMaps()).find(([, m]) => m.table.endsWith('/' + fieldBossKey))?.[0];
}

/** Spawnpunkte je Pet und Karte in Kartenpixeln. */
export function petSpawns(): Record<number, Record<string, [number, number][]>> {
  const maps = rawMaps();
  const raw = read<{ monsters: Record<string, number> }>('pets/pets.json');
  const spawns = read<Record<string, Record<string, [number, number][]>>>('pets/spawns.json');
  const out: Record<number, Record<string, [number, number][]>> = {};
  for (const [key, m] of Object.entries(maps))
    for (const [npc, points] of Object.entries(spawns[m.table] ?? {})) {
      const pet = raw.monsters[npc];
      if (!pet) continue;
      ((out[pet] ??= {})[key] ??= []).push(...points.map(([x, y]) => toPixel(m, x, y)));
    }
  return out;
}

/** Feldboss in Kartenpixeln (nur Karten mit Kacheln). */
export function bossPixel(fieldBossKey: string, b: { x: number; y: number }): [number, number] | null {
  const key = mapKeyOf(fieldBossKey);
  return key ? toPixel(rawMaps()[key], b.x, b.y) : null;
}
