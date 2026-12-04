// Kopiert Bilder aus dem App-Projekt und docs/media nach public/gen/, damit es nur eine Quelle gibt.
// Läuft automatisch vor "dev" und "build".
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const web = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const repo = path.resolve(web, '..');
const out = path.join(web, 'public', 'gen');
const copies = [
  ['AetherDPS.App/Assets/pets', 'pets'],
  ['AetherDPS.App/Assets/Classes', 'classes'],
  ['AetherDPS.App/Assets/icon.png', 'icon.png'],
  ['docs/media', 'media'],
  // Kartenkacheln der Pet-Karte (tools/update-pet-data.py), auch für Feldbosse und die Karten-Seite
  ['AetherDPS.App/Assets/maps', 'maps'],
  // Eigenes Icon-Set (Emblem-Stil) und Übersicht, Quelle: assets/brand (tools/icons/slice.py)
  ['assets/brand/icons/emblem/64', 'brand/64'],
  ['assets/brand/icons/emblem/96', 'brand/96'],
  ['assets/brand/icons/emblem/128', 'brand/128'],
];

fs.rmSync(out, { recursive: true, force: true });
for (const [from, to] of copies) fs.cpSync(path.join(repo, from), path.join(out, to), { recursive: true });
fs.cpSync(path.join(repo, 'AetherDPS.App/Assets/icon.png'), path.join(web, 'public', 'favicon.png'));
console.log('Bilder nach public/gen kopiert');
