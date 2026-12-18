import { test } from 'node:test';
import assert from 'node:assert/strict';
import { join, loudness, wav } from '../src/voice/pcm.ts';

test('录音拼接并编码成服务器认得的 WAV', () => {
  const b = new DataView(wav(join([new Float32Array([0, 1]), new Float32Array([-2])]), 24000));
  const text = (at: number) => String.fromCharCode(...[0, 1, 2, 3].map((i) => b.getUint8(at + i)));
  assert.deepEqual([text(0), text(8), text(36)], ['RIFF', 'WAVE', 'data']);
  assert.deepEqual([b.byteLength, b.getUint32(4, true), b.getUint32(24, true), b.getUint32(40, true)], [50, 42, 24000, 6]);
  assert.deepEqual([b.getInt16(44, true), b.getInt16(46, true), b.getInt16(48, true)], [0, 32767, -32767]);
});

test('音量：静音为零，说话有起伏，大喊不越界', () => {
  const tone = (a: number) => Float32Array.from({ length: 1024 }, (_, i) => a * Math.sin(i / 5));
  assert.equal(loudness(new Float32Array(1024)), 0);
  assert.ok(loudness(tone(0.05)) > 0.3 && loudness(tone(0.05)) < loudness(tone(0.2)));
  assert.equal(loudness(tone(1)), 1);
  assert.equal(loudness(new Float32Array()), 0);
});
