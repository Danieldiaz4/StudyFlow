// Genera los tonos de aviso de StudyFlow (Resources/Raw/alert_*.wav) y los que confirman una pausa o una reanudación
// (session_*.wav): PCM de 16 bits, mono, sin dependencias.
//   node tools/sounds/generate.mjs           genera y comprueba
//   node tools/sounds/generate.mjs --check   solo comprueba los archivos existentes
// La comprobación falla si un aviso no dura entre 1 y 3 s o una confirmación entre 0,2 y 0,6 s, si satura, o no empieza y acaba en silencio.
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const RATE = 22050;
const PEAK = 0.7;
const output = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'Resources', 'Raw');

// Nota: suma de parciales [múltiplo de la frecuencia, amplitud, segundos hasta caer a 1/e], con ataque suave.
const note = (at, frequency, attack, partials, gain = 1) => ({ at, frequency, attack, partials, gain });

const BELL = [[1, 1, 0.55], [2, 0.5, 0.4], [2.76, 0.3, 0.22], [5.4, 0.12, 0.08]];
const BOWL = [[1, 1, 0.9], [1.006, 0.8, 0.9], [2.71, 0.45, 0.5], [5.15, 0.12, 0.2]];
const MARIMBA = [[1, 1, 0.22], [3.93, 0.25, 0.06], [9.2, 0.05, 0.02]];
const HARP = [[1, 1, 0.5], [2, 0.45, 0.3], [3, 0.25, 0.2], [4, 0.12, 0.12]];
const TAP = [[1, 1, 0.09], [2, 0.3, 0.05]];

const tones = {
  alert_bell: { seconds: 2.4, notes: [note(0, 880, 0.006, BELL), note(0.55, 659.25, 0.006, BELL)] },
  alert_bowl: { seconds: 3, notes: [note(0, 329.63, 0.05, BOWL)] },
  alert_marimba: {
    seconds: 1.5,
    notes: [523.25, 659.25, 783.99, 1046.5].map((frequency, i) => note(i * 0.16, frequency, 0.005, MARIMBA)),
  },
  alert_harp: {
    seconds: 2.2,
    notes: [783.99, 587.33, 493.88, 392].map((frequency, i) => note(i * 0.2, frequency, 0.008, HARP, 0.8 + i * 0.07)),
  },
  // Dos notas: bajan al pausar y suben al reanudar.
  session_pause: { seconds: 0.45, fade: 0.1, notes: [note(0, 587.33, 0.008, TAP), note(0.12, 392, 0.008, TAP)] },
  session_resume: { seconds: 0.45, fade: 0.1, notes: [note(0, 392, 0.008, TAP), note(0.12, 587.33, 0.008, TAP)] },
};

function render({ seconds, notes, fade: fadeSeconds = 0.25 }) {
  const samples = new Float64Array(Math.round(seconds * RATE));
  for (const { at, frequency, attack, partials, gain } of notes) {
    for (let i = Math.round(at * RATE); i < samples.length; i++) {
      const t = i / RATE - at;
      if (t <= 0) continue;
      const rise = t < attack ? (1 - Math.cos((Math.PI * t) / attack)) / 2 : 1;
      let value = 0;
      for (const [ratio, amplitude, decay] of partials)
        value += amplitude * Math.exp(-t / decay) * Math.sin(2 * Math.PI * frequency * ratio * t);
      samples[i] += gain * rise * value;
    }
  }
  // Caída final hasta cero, para que no se corte con un chasquido.
  const fade = Math.round(fadeSeconds * RATE);
  for (let i = 0; i < fade; i++) samples[samples.length - 1 - i] *= (1 - Math.cos((Math.PI * i) / fade)) / 2;
  const peak = samples.reduce((max, value) => Math.max(max, Math.abs(value)), 0);
  return samples.map(value => (value * PEAK) / peak);
}

function encode(samples) {
  const buffer = Buffer.alloc(44 + samples.length * 2);
  buffer.write('RIFF', 0);
  buffer.writeUInt32LE(36 + samples.length * 2, 4);
  buffer.write('WAVEfmt ', 8);
  buffer.writeUInt32LE(16, 16);
  buffer.writeUInt16LE(1, 20); // PCM
  buffer.writeUInt16LE(1, 22); // mono
  buffer.writeUInt32LE(RATE, 24);
  buffer.writeUInt32LE(RATE * 2, 28);
  buffer.writeUInt16LE(2, 32);
  buffer.writeUInt16LE(16, 34);
  buffer.write('data', 36);
  buffer.writeUInt32LE(samples.length * 2, 40);
  samples.forEach((value, i) => buffer.writeInt16LE(Math.round(value * 32767), 44 + i * 2));
  return buffer;
}

function check(name) {
  const file = readFileSync(join(output, `${name}.wav`));
  const problems = [];
  if (file.toString('latin1', 0, 4) !== 'RIFF' || file.toString('latin1', 36, 40) !== 'data') problems.push('cabecera');
  if (file.readUInt16LE(22) !== 1 || file.readUInt16LE(34) !== 16) problems.push('no es mono de 16 bits');
  const rate = file.readUInt32LE(24);
  const samples = [];
  for (let at = 44; at < file.length; at += 2) samples.push(file.readInt16LE(at) / 32767);
  const peakOf = list => list.reduce((max, value) => Math.max(max, Math.abs(value)), 0);
  const seconds = samples.length / rate;
  const peak = peakOf(samples);
  // Primeras y últimas muestras (0,2 ms y 5 ms): prácticamente en silencio.
  const start = peakOf(samples.slice(0, 5));
  const end = peakOf(samples.slice(-Math.round(0.005 * rate)));
  const [min, max] = name.startsWith('session_') ? [0.2, 0.6] : [1, 3];
  if (seconds < min || seconds > max) problems.push('duración');
  if (peak > 0.9 || peak < 0.5) problems.push('pico');
  if (samples[0] !== 0 || start > 0.02) problems.push('no empieza en silencio');
  if (samples.at(-1) !== 0 || end > 0.002) problems.push('no acaba en silencio');
  console.log(`${name}: ${seconds.toFixed(2)} s, pico ${peak.toFixed(3)}, inicio ${start.toFixed(4)}, final ${end.toFixed(4)}, ` +
    `${Math.round(file.length / 1024)} KB ${problems.length ? `ERROR: ${problems.join(', ')}` : 'correcto'}`);
  return problems.length === 0;
}

if (!process.argv.includes('--check'))
  for (const [name, tone] of Object.entries(tones)) writeFileSync(join(output, `${name}.wav`), encode(render(tone)));
if (!Object.keys(tones).map(check).every(Boolean)) process.exitCode = 1;
