import { useEffect, useRef } from 'react';
import { createPortal } from 'react-dom';
import { brush, ORB, RIM, type Brush, type Mood } from '../voice/aurora';

const light = () => document.documentElement.dataset.theme === 'light' ? 1 : 0;

/** Runs a frame loop while the canvas can be seen; returns how to stop it. */
/** Runs each with every frame while it is seen. each returning false sleeps the loop: no frame is
 * asked for until wake. */
function loop(c: HTMLCanvasElement, each: (dt: number) => boolean | void) {
  let frame = 0, last = 0, seen = true, asleep = false;
  const draw = (ms: number) => { frame = 0; const dt = Math.min(0.05, last ? (ms - last) / 1000 : 0.016); last = ms; asleep = each(dt) === false; run(); };
  const run = () => { if (!frame && seen && !asleep && !document.hidden) frame = requestAnimationFrame(draw); };
  const look = new IntersectionObserver((es) => { seen = es[es.length - 1].isIntersecting; last = 0; run(); });
  look.observe(c);
  const back = () => { last = 0; run(); };
  document.addEventListener('visibilitychange', back);
  run();
  const stop = () => { seen = false; cancelAnimationFrame(frame); look.disconnect(); document.removeEventListener('visibilitychange', back); };
  return Object.assign(stop, { wake: () => { if (asleep) { asleep = false; last = 0; run(); } } });
}
const still = () => matchMedia('(prefers-reduced-motion: reduce)').matches;
const near = (a: number, b: number, speed: number, dt: number) => a + (b - a) * Math.min(1, dt * speed);
/** Whether a frame would look like the last one painted: then the GPU is spared it. */
function changed() {
  let was = '';
  return (...v: number[]) => { const now = v.map((x) => x.toFixed(3)).join(); if (now === was) return false; was = now; return true; };
}

/** The orb. level is asked for with every frame, so a voice moves it without renders. */
export function Aurora({ size, mood = 'idle', level }: { size: number; mood?: Mood; level?: () => number }) {
  const box = useRef<HTMLSpanElement>(null);
  const now = useRef({ mood, level });
  now.current = { mood, level };
  useEffect(() => {
    // A context that was given up cannot be asked for again on the same canvas: each size gets its own.
    const c = document.createElement('canvas'), px = Math.round(size * Math.min(2, devicePixelRatio || 1));
    c.width = c.height = px;
    const b = brush(c, ORB);
    if (!b) return; // the plain glow underneath stays
    b.set({ size: px });
    box.current!.append(c);
    box.current!.classList.add('lit');
    let t = 8, lv = 0.1, heat = 0, dim = now.current.mood === 'off' ? 1 : 0;
    const fresh = changed();
    const stop = loop(c, (dt) => {
      const { mood: m, level: f } = now.current, want = m === 'live' || m === 'cancel' ? Math.max(0.1, f?.() ?? 0) : m === 'idle' ? 0.12 + 0.05 * Math.sin(t * 0.9) : 0;
      lv = near(lv, want, want > lv ? 18 : 6, dt); // rises at once, sinks slowly
      heat = near(heat, m === 'cancel' ? 1 : 0, 9, dt);
      dim = near(dim, m === 'off' ? 1 : 0, 6, dt);
      t += still() ? 0 : dt * (1 + lv * 1.6);
      if (!fresh(t, lv, heat, dim, light())) return; // reduced motion, or settled
      b.set({ t, level: lv, heat, dim, day: light() });
      b.paint();
    });
    return () => { stop(); b.end(); c.remove(); };
  }, [size]);
  return <span ref={box} className="aurora" style={{ width: size, height: size }} aria-hidden="true" />;
}

/** The light that runs round the edge of the screen. It stands over everything, also over the sheet. */
export function Rim({ mood, level }: { mood: Mood; level: () => number }) {
  const at = useRef<HTMLDivElement>(null);
  const now = useRef({ mood, level });
  now.current = { mood, level };
  const wake = useRef(() => {});
  useEffect(() => { wake.current(); }, [mood]);
  useEffect(() => {
    const c = document.createElement('canvas');
    let b: Brush | null = brush(c, RIM);
    if (!b) return;
    const host = at.current!, top = host as HTMLElement & { showPopover?: () => void };
    host.append(c);
    try { top.showPopover?.(); } catch { /* it stays where it is */ }
    const unit = Math.min(1.5, devicePixelRatio || 1); // it is all blur: more pixels would not show
    const fit = () => { c.width = Math.round(innerWidth * unit); c.height = Math.round(innerHeight * unit); b!.set({ box: [innerWidth, innerHeight], unit, round: innerWidth < 700 ? 48 : 12 }); };
    fit();
    addEventListener('resize', fit);
    let t = 2, lv = 0, heat = 0, show = still() ? 1 : 0, glow = 1;
    const fresh = changed();
    const stop = loop(c, (dt) => {
      const { mood: m, level: f } = now.current, want = m === 'live' || m === 'cancel' ? Math.max(0.12, f()) : 0;
      lv = near(lv, want, want > lv ? 16 : 5, dt);
      heat = near(heat, m === 'cancel' ? 1 : 0, 9, dt);
      glow = near(glow, m === 'off' ? 0 : m === 'idle' ? 0.6 : 1, 5, dt);
      show = Math.min(1, show + dt / 0.85);
      t += still() ? 0 : dt * (1 + lv);
      c.style.opacity = glow.toFixed(3);
      // Faded out for good: no more frames until the mood changes.
      if (glow < 0.004 && m === 'off') { c.style.opacity = '0'; return false; }
      // Faded out, or nothing moves (reduced motion): the last frame stands.
      if (glow < 0.004 || !fresh(t, lv, heat, show, innerWidth, innerHeight)) return;
      b!.set({ t, level: lv, heat, show: 1 - (1 - show) ** 2 });
      b!.paint();
    });
    wake.current = stop.wake;
    return () => { wake.current = () => {}; stop(); removeEventListener('resize', fit); b?.end(); b = null; c.remove(); };
  }, []);
  return createPortal(<div ref={at} className="rim" popover="manual" aria-hidden="true" />, document.body);
}
