// What becomes of recorded samples before they are sent. No browser needed, so it can be tested.

/** The rate recordings are sent at: plenty for speech, small enough for a slow connection. */
export const SEND_RATE = 24000;

export function join(parts: Float32Array[]): Float32Array {
  const out = new Float32Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const p of parts) { out.set(p, at); at += p.length; }
  return out;
}

/** Samples as a WAV of one channel in 16 bits. */
export function wav(samples: Float32Array, rate: number): ArrayBuffer {
  const b = new ArrayBuffer(44 + samples.length * 2), v = new DataView(b);
  const text = (at: number, s: string) => { for (let i = 0; i < s.length; i++) v.setUint8(at + i, s.charCodeAt(i)); };
  text(0, 'RIFF'); v.setUint32(4, b.byteLength - 8, true); text(8, 'WAVEfmt ');
  v.setUint32(16, 16, true); v.setUint16(20, 1, true); v.setUint16(22, 1, true);
  v.setUint32(24, rate, true); v.setUint32(28, rate * 2, true); v.setUint16(32, 2, true); v.setUint16(34, 16, true);
  text(36, 'data'); v.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) v.setInt16(44 + i * 2, Math.round(Math.max(-1, Math.min(1, samples[i])) * 32767), true);
  return b;
}

/** How loud a moment sounds, 0 to 1: quiet speech already moves it, a shout does not pin it. */
export function loudness(samples: Float32Array): number {
  let sum = 0;
  for (const x of samples) sum += x * x;
  const db = 10 * Math.log10(sum / Math.max(1, samples.length) + 1e-10);
  return Math.max(0, Math.min(1, (db + 52) / 38));
}
