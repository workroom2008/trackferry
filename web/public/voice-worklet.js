// Hands the microphone's samples to the page, a few milliseconds at a time.
class VoiceTap extends AudioWorkletProcessor {
  constructor() { super(); this.buf = new Float32Array(1024); this.n = 0; }
  process(inputs) {
    const ch = inputs[0]?.[0];
    if (!ch) return true;
    for (let i = 0; i < ch.length; i++) {
      this.buf[this.n++] = ch[i];
      if (this.n === this.buf.length) { this.port.postMessage(this.buf); this.n = 0; }
    }
    return true;
  }
}
registerProcessor('voice-tap', VoiceTap);
