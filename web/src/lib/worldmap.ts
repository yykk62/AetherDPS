// Weltkarte im Browser: Kacheln aus /gen/maps/<karte>/<Spalte>_<Zeile>.jpg (wie PetMapView in der App),
// darauf Punkte (Pet-Spawns) und Marken (Feldbosse). Verschieben mit Maus oder Finger, Zoom mit Rad, Zwei-Finger oder Knöpfen.

export interface MapDef { key: string; name: string; tile: number; grid: number; tiles: [number, number][] }
export interface WorldData {
  maps: MapDef[];
  pets: Record<string, Record<string, [number, number][]>>;
  bosses: Record<string, { slot: number; name: string; x: number; y: number }[]>;
}

export interface MapPoint {
  x: number;
  y: number;
  color: string;
  /** Radius in Bildschirmpixeln. */
  r: number;
  /** Nummer in der Marke (Feldbosse). */
  label?: string;
  /** Text beim Darüberfahren. */
  title?: string;
  /** Hervorgehoben (Ring). */
  strong?: boolean;
  data?: unknown;
}

let worldData: Promise<WorldData> | undefined;
/** Kartendaten einmal laden (src/pages/data/welt.json.ts). */
export function loadWorld(): Promise<WorldData> {
  worldData ??= fetch('/data/welt.json').then((r) => r.json() as Promise<WorldData>);
  return worldData;
}

const tileCache = new Map<string, HTMLImageElement>();
function tileImage(key: string, col: number, row: number, onload: () => void) {
  const src = `/gen/maps/${key}/${col}_${row}.jpg`;
  let img = tileCache.get(src);
  if (!img) {
    img = new Image();
    img.decoding = 'async';
    img.src = src;
    tileCache.set(src, img);
  }
  if (!img.complete) img.addEventListener('load', onload, { once: true });
  return img;
}

export class WorldMap {
  private ctx: CanvasRenderingContext2D;
  private map?: MapDef;
  private points: MapPoint[] = [];
  private scale = 0.05;
  private ox = 0;
  private oy = 0;
  private hover: MapPoint | null = null;
  private frame = 0;
  private pointers = new Map<number, { x: number; y: number }>();
  private moved = false;
  private tip: HTMLElement;
  /** Klick auf eine Marke (oder ins Leere: null). */
  onPick?: (p: MapPoint | null) => void;
  /** Darüberfahren (für Listen, die mitleuchten sollen). */
  onHover?: (p: MapPoint | null) => void;

  constructor(private canvas: HTMLCanvasElement) {
    this.ctx = canvas.getContext('2d')!;
    this.tip = Object.assign(document.createElement('div'), { className: 'map-tip', hidden: true });
    canvas.parentElement!.append(this.tip);
    new ResizeObserver(() => this.resize()).observe(canvas);
    canvas.addEventListener('wheel', (e) => {
      e.preventDefault();
      this.zoomAt(e.offsetX, e.offsetY, Math.exp(-e.deltaY * 0.0015));
    }, { passive: false });
    canvas.addEventListener('pointerdown', (e) => {
      canvas.setPointerCapture(e.pointerId);
      this.pointers.set(e.pointerId, { x: e.offsetX, y: e.offsetY });
      this.moved = false;
    });
    canvas.addEventListener('pointermove', (e) => this.move(e));
    const up = (e: PointerEvent) => {
      const was = this.pointers.get(e.pointerId);
      this.pointers.delete(e.pointerId);
      if (was && !this.moved && e.type === 'pointerup') this.onPick?.(this.pick(e.offsetX, e.offsetY));
    };
    canvas.addEventListener('pointerup', up);
    canvas.addEventListener('pointercancel', up);
    canvas.addEventListener('pointerleave', () => this.setHover(null, 0, 0));
    this.resize();
  }

  /** Schlüssel der gezeigten Karte. */
  get key() {
    return this.map?.key;
  }

  /** Karte wechseln; zeigt sie ganz. */
  setMap(map: MapDef) {
    this.map = map;
    this.fitTiles();
  }

  setPoints(points: MapPoint[]) {
    this.points = points;
    this.draw();
  }

  /** Ganze Karte (alle Kacheln) einpassen. */
  fitTiles() {
    if (!this.map) return;
    const t = this.map.tile;
    const cols = this.map.tiles.map(([c]) => c);
    const rows = this.map.tiles.map(([, r]) => r);
    this.fitBox(Math.min(...cols) * t, Math.min(...rows) * t, (Math.max(...cols) + 1) * t, (Math.max(...rows) + 1) * t);
  }

  /** Auf Punkte einpassen (mit Rand, nicht näher als nötig). */
  fitPoints(points: { x: number; y: number }[]) {
    if (!points.length) return this.fitTiles();
    const xs = points.map((p) => p.x), ys = points.map((p) => p.y);
    const pad = this.map ? this.map.tile * 0.35 : 400;
    this.fitBox(Math.min(...xs) - pad, Math.min(...ys) - pad, Math.max(...xs) + pad, Math.max(...ys) + pad);
  }

  zoomBy(f: number) {
    this.zoomAt(this.canvas.clientWidth / 2, this.canvas.clientHeight / 2, f);
  }

  private lastBox?: [number, number, number, number];

  private fitBox(x0: number, y0: number, x1: number, y1: number) {
    this.lastBox = [x0, y0, x1, y1];
    const w = this.canvas.clientWidth || 600, h = this.canvas.clientHeight || 400;
    this.scale = Math.min(w / (x1 - x0), h / (y1 - y0), this.maxScale());
    this.ox = (x0 + x1) / 2 - w / 2 / this.scale;
    this.oy = (y0 + y1) / 2 - h / 2 / this.scale;
    this.draw();
  }

  private maxScale() {
    return this.map ? (3 * 512) / this.map.tile : 1;
  }

  private zoomAt(sx: number, sy: number, f: number) {
    const s = Math.min(this.maxScale(), Math.max(0.005, this.scale * f));
    const wx = this.ox + sx / this.scale, wy = this.oy + sy / this.scale;
    this.scale = s;
    this.ox = wx - sx / s;
    this.oy = wy - sy / s;
    this.draw();
  }

  private move(e: PointerEvent) {
    const prev = this.pointers.get(e.pointerId);
    if (!prev) {
      const p = this.pick(e.offsetX, e.offsetY);
      this.setHover(p, e.offsetX, e.offsetY);
      return;
    }
    const cur = { x: e.offsetX, y: e.offsetY };
    if (this.pointers.size === 2) {
      // Zwei Finger: Abstand ändert den Zoom
      const other = [...this.pointers.entries()].find(([id]) => id !== e.pointerId)![1];
      const before = Math.hypot(prev.x - other.x, prev.y - other.y);
      const after = Math.hypot(cur.x - other.x, cur.y - other.y);
      if (before > 0) this.zoomAt((cur.x + other.x) / 2, (cur.y + other.y) / 2, after / before);
    } else {
      const dx = cur.x - prev.x, dy = cur.y - prev.y;
      if (Math.abs(dx) + Math.abs(dy) > 2) this.moved = true;
      this.ox -= dx / this.scale;
      this.oy -= dy / this.scale;
      this.draw();
    }
    this.pointers.set(e.pointerId, cur);
  }

  private pick(sx: number, sy: number): MapPoint | null {
    let best: MapPoint | null = null, dist = Infinity;
    for (const p of this.points) {
      if (!p.title) continue;
      const d = Math.hypot((p.x - this.ox) * this.scale - sx, (p.y - this.oy) * this.scale - sy);
      if (d < Math.max(10, p.r + 4) && d < dist) { best = p; dist = d; }
    }
    return best;
  }

  private setHover(p: MapPoint | null, sx: number, sy: number) {
    if (p !== this.hover) {
      this.hover = p;
      this.onHover?.(p);
      this.canvas.style.cursor = p ? 'pointer' : 'grab';
      this.draw();
    }
    this.tip.hidden = !p;
    if (p) {
      this.tip.textContent = p.title!;
      this.tip.style.left = `${sx}px`;
      this.tip.style.top = `${sy}px`;
    }
  }

  /** Marke von außen hervorheben (z. B. beim Darüberfahren in einer Liste). */
  highlight(p: MapPoint | null) {
    this.hover = p;
    this.draw();
  }

  private resize() {
    const dpr = window.devicePixelRatio || 1;
    const w = this.canvas.clientWidth, h = this.canvas.clientHeight;
    if (!w || !h) return;
    const first = this.canvas.width === 300 && this.canvas.height === 150;
    this.canvas.width = Math.round(w * dpr);
    this.canvas.height = Math.round(h * dpr);
    // Beim ersten Messen die zuletzt gewünschte Ansicht wiederholen (vorher war die Größe unbekannt)
    if (first && this.lastBox) this.fitBox(...this.lastBox);
    this.draw();
  }

  draw() {
    cancelAnimationFrame(this.frame);
    this.frame = requestAnimationFrame(() => this.paint());
  }

  private paint() {
    const { ctx, map } = this;
    const dpr = window.devicePixelRatio || 1;
    const w = this.canvas.clientWidth, h = this.canvas.clientHeight;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.fillStyle = '#11141b'; // Meeresfarbe der Kacheln, damit fehlende Kacheln nicht auffallen
    ctx.fillRect(0, 0, w, h);
    if (!map) return;
    const s = this.scale, cell = map.tile * s;
    for (const [c, r] of map.tiles) {
      const x = (c * map.tile - this.ox) * s, y = (r * map.tile - this.oy) * s;
      if (x > w || y > h || x + cell < 0 || y + cell < 0) continue;
      const img = tileImage(map.key, c, r, () => this.draw());
      if (img.complete && img.naturalWidth) ctx.drawImage(img, x, y, cell + 0.5, cell + 0.5);
    }
    // Leichte Abdunklung, damit die Punkte lesbar bleiben
    ctx.fillStyle = 'rgba(16, 14, 23, 0.28)';
    ctx.fillRect(0, 0, w, h);

    const ordered = [...this.points].sort((a, b) => Number(!!a.strong) - Number(!!b.strong));
    for (const p of ordered) {
      const x = (p.x - this.ox) * s, y = (p.y - this.oy) * s;
      if (x < -20 || y < -20 || x > w + 20 || y > h + 20) continue;
      const on = p === this.hover;
      const r = p.r + (on ? 3 : 0);
      ctx.beginPath();
      ctx.arc(x, y, r, 0, Math.PI * 2);
      ctx.fillStyle = p.color;
      ctx.fill();
      if (p.strong || on || p.label) {
        ctx.lineWidth = on ? 3 : 2;
        ctx.strokeStyle = on ? '#f5cf86' : p.strong ? '#fbf6ec' : 'rgba(16, 14, 23, 0.9)';
        ctx.stroke();
      }
      if (p.label) {
        ctx.fillStyle = '#17141f';
        ctx.font = `600 ${Math.round(r * 1.05)}px Bahnschrift, Barlow, sans-serif`;
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText(p.label, x, y + 0.5);
      }
    }
  }
}

/** Fraktion aus dem Browser (gemeinsam für Pets, Feldbosse und Karte). */
export type Faction = 'elyos' | 'asmodian' | 'abyss';
const FACTION_KEY = 'aetherdps.faction';
export function loadFaction(): Faction {
  try {
    const v = localStorage.getItem(FACTION_KEY);
    if (v === 'elyos' || v === 'asmodian' || v === 'abyss') return v;
  } catch { /* gesperrt */ }
  return 'elyos';
}
export function saveFaction(f: Faction) {
  try { localStorage.setItem(FACTION_KEY, f); } catch { /* gesperrt */ }
}
export const FACTION_MAP: Record<Faction, string> = { elyos: 'verteron', asmodian: 'altgard', abyss: 'abyss' };
