import { join, loudness, SEND_RATE, wav } from './pcm';

export type MicTrouble = 'insecure' | 'denied' | 'none' | 'busy' | 'unsupported';
export class MicError extends Error { constructor(readonly why: MicTrouble) { super(why); } }

/** Whether a page opened this way may use the microphone at all. */
export const micPossible = () => window.isSecureContext && !!navigator.mediaDevices?.getUserMedia;

const BEFORE = 0.18; // seconds from before the press: people begin to speak while they press

/** The microphone, open while the panel is, so that a press records from its first syllable. */
export class Mic {
  level = 0;
  private parts: Float32Array[] = [];
  private lead: Float32Array[] = [];
  private on = false;
  private constructor(private stream: MediaStream, private ctx: AudioContext, private node: AudioWorkletNode, onLost: () => void) {
    const keep = Math.ceil(BEFORE * ctx.sampleRate / 1024);
    node.port.onmessage = (e: MessageEvent<Float32Array>) => {
      this.level = loudness(e.data);
      if (this.on) this.parts.push(e.data);
      else { this.lead.push(e.data); if (this.lead.length > keep) this.lead.shift(); }
    };
    stream.getAudioTracks()[0].addEventListener('ended', onLost);
  }

  static async open(onLost: () => void): Promise<Mic> {
    if (!window.isSecureContext) throw new MicError('insecure');
    if (!navigator.mediaDevices?.getUserMedia || typeof AudioWorkletNode === 'undefined') throw new MicError('unsupported');
    let stream: MediaStream | undefined, ctx: AudioContext | undefined;
    try {
      stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
      ctx = new AudioContext({ latencyHint: 'interactive' });
      await ctx.audioWorklet.addModule('/voice-worklet.js');
      const node = new AudioWorkletNode(ctx, 'voice-tap', { numberOfInputs: 1, numberOfOutputs: 1 });
      ctx.createMediaStreamSource(stream).connect(node);
      node.connect(ctx.destination); // it outputs silence; some browsers only run what is connected
      ctx.resume().catch(() => {}); // not awaited: some browsers only resume on a press, which begin() is
      return new Mic(stream, ctx, node, onLost);
    } catch (e) {
      stream?.getTracks().forEach((t) => t.stop());
      void ctx?.close().catch(() => {});
      const name = (e as DOMException)?.name;
      throw new MicError(name === 'NotAllowedError' || name === 'SecurityError' ? 'denied' : name === 'NotFoundError' || name === 'OverconstrainedError' ? 'none' : name === 'NotReadableError' || name === 'AbortError' ? 'busy' : 'unsupported');
    }
  }

  /** fresh: leave out what came before the press (this device was just playing music aloud). */
  begin(fresh = false) {
    this.ctx.resume().catch(() => {});
    this.parts = fresh ? [] : this.lead;
    this.lead = [];
    this.on = true;
  }

  /** Ends the recording and returns it as a WAV; what is said while letting go is still taken. */
  async end(): Promise<Blob> {
    await new Promise((r) => setTimeout(r, 140));
    const all = this.take(), from = this.ctx.sampleRate;
    // Nothing came in (the browser kept the audio stopped): say so rather than send silence.
    if (all.length < from / 10) throw new Error('没录到声音，再按住说一次；还不行就关掉面板重开');
    let out = all, rate = from;
    if (from > SEND_RATE) {
      try {
        const off = new OfflineAudioContext(1, Math.ceil(all.length * SEND_RATE / from), SEND_RATE);
        const buf = off.createBuffer(1, all.length, from);
        buf.copyToChannel(all as Float32Array<ArrayBuffer>, 0);
        const src = off.createBufferSource();
        src.buffer = buf;
        src.connect(off.destination);
        src.start();
        out = (await off.startRendering()).getChannelData(0);
        rate = SEND_RATE;
      } catch { out = all; rate = from; /* the server converts it too */ }
    }
    return new Blob([wav(out, rate)], { type: 'audio/wav' });
  }

  drop() { this.take(); }

  private take() {
    const all = join(this.parts);
    this.on = false;
    this.parts = [];
    return all;
  }

  close() {
    this.on = false;
    this.node.port.onmessage = null;
    this.stream.getTracks().forEach((t) => t.stop());
    void this.ctx.close().catch(() => {});
  }
}
