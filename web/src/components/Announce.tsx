import { useCallback, useEffect, useRef, useState } from 'react';
import { api, type AnnounceJob, type AnnounceTargets, type ApiError } from '../api';
import { here, useHere } from '../here';
import { Mic, MicError, type MicTrouble } from '../voice/mic';
import { Aurora, Rim } from './Aurora';
import { Sheet } from './Sheet';
import { SpeakerTiles } from './SpeakerTiles';
import type { Mood } from '../voice/aurora';
import './announce.css';

const KEY = 'trackferry.announce';
const UP = 76; // how far up takes it back
interface Kept { off: string[]; volume: number; chime: boolean }
const kept = (): Kept => {
  try {
    const k = JSON.parse(localStorage.getItem(KEY) ?? 'null');
    if (k) return { off: Array.isArray(k.off) ? k.off : [], volume: Number(k.volume) || 0, chime: k.chime !== false };
  } catch { /* starts fresh */ }
  return { off: [], volume: 0, chime: true };
};
const buzz = (ms: number | number[]) => { try { navigator.vibrate?.(ms); } catch { /* not on this device */ } };

const troubles: Record<MicTrouble, [string, string]> = {
  insecure: ['这个地址用不了麦克风', '浏览器只让 https 网页录音。换成 https 地址打开，或者用安卓、Windows 客户端。'],
  denied: ['没有麦克风权限', '在浏览器的网站设置里允许使用麦克风，再点「再试一次」。'],
  none: ['没找到麦克风', '接上麦克风再试一次。'],
  busy: ['麦克风被占用了', '关掉正在通话或录音的应用，再试一次。'],
  unsupported: ['这个浏览器不能录音', '更新浏览器，或者用安卓、Windows 客户端。'],
};
const stateText = (t: AnnounceJob['targets'][number]) => t.state === 'waiting' ? '等待播放' : t.state === 'playing' ? '正在播' : t.state === 'done' ? (t.resumed ? '播完，接着放歌' : '播完了') : t.state === 'cancelled' ? '已停止' : '没播成';

/** Says something on the speakers: pick them, hold the aurora, let go to send. */
export function AnnounceSheet({ onClose }: { onClose: () => void }) {
  const [list, setList] = useState<AnnounceTargets | null>(null);
  const [own, setOwn] = useState(kept);
  const [trouble, setTrouble] = useState<MicTrouble | null>(null);
  const [ready, setReady] = useState(false);
  const [phase, setPhase] = useState<'idle' | 'live' | 'sending'>('idle');
  const [away, setAway] = useState(false); // the finger is where letting go takes it back
  const [left, setLeft] = useState(0);
  const [job, setJob] = useState<AnnounceJob | null>(null);
  const [said, setSaid] = useState<{ bad: boolean; text: string } | null>(null);
  const mic = useRef<Mic | null>(null);
  const press = useRef<{ id: number; y: number; at: number; away: boolean } | null>(null);
  const music = useRef(false);
  const top = useRef<HTMLDivElement>(null);
  const [floor, setFloor] = useState(0); // what is above the light keeps its height while a finger is on it
  const alive = useRef(true);
  const opening = useRef(0);
  const h = useHere();
  const sounding = useRef(h.on);
  sounding.current = h.on;

  const save = (next: Partial<Kept>) => setOwn((o) => {
    const k = { ...o, ...next };
    try { localStorage.setItem(KEY, JSON.stringify(k)); } catch { /* not kept */ }
    return k;
  });
  const load = useCallback(() => api.announceTargets().then((l) => { if (alive.current) setList(l); }, (e: ApiError) => { if (alive.current) setSaid({ bad: true, text: e.message }); }), []);
  const shut = useCallback(() => { opening.current++; mic.current?.close(); mic.current = null; setReady(false); }, []);
  const goOn = useCallback(() => { if (music.current) { music.current = false; if (!sounding.current) here.toggle(); } }, []);
  const giveUp = useCallback(() => {
    if (!press.current) return;
    press.current = null;
    mic.current?.drop();
    setPhase('idle'); setAway(false);
    goOn();
  }, [goOn]);
  const open = useCallback(async () => {
    const mine = ++opening.current;
    setTrouble(null);
    try {
      const m = await Mic.open(() => { giveUp(); shut(); setTrouble('busy'); });
      if (!alive.current || mine !== opening.current) { m.close(); return; }
      mic.current = m;
      setReady(true);
      setSaid((x) => x?.bad ? x : null);
    } catch (e) {
      if (alive.current && mine === opening.current) setTrouble(e instanceof MicError ? e.why : 'unsupported');
    }
  }, [giveUp, shut]);

  // The microphone is asked for only once the speakers are known to take a voice: where they
  // cannot, its light never comes on.
  const usable = !!list && !list.unavailable;
  const can = useRef(false);
  can.current = usable;
  useEffect(() => {
    alive.current = true;
    void load();
    // The light of the microphone does not stay on behind another app.
    const seen = () => { if (document.hidden) { giveUp(); shut(); } else if (!mic.current && can.current) void open(); };
    document.addEventListener('visibilitychange', seen);
    return () => { alive.current = false; document.removeEventListener('visibilitychange', seen); giveUp(); shut(); };
  }, [load, open, giveUp, shut]);
  useEffect(() => {
    if (!usable) { giveUp(); shut(); return; }
    if (!mic.current && !document.hidden) void open();
  }, [usable, open, giveUp, shut]);

  // How it goes on the speakers.
  useEffect(() => {
    if (!job || job.done) return;
    let t = 0, stop = false, missed = 0;
    const look = () => api.announceState(job.id).then((j) => { missed = 0; if (!stop) setJob(j); }, (e: ApiError) => {
      if (stop) return;
      if (e.status === 404 || ++missed > 8) { setJob(null); setSaid({ bad: true, text: '不知道后来播得怎么样了' }); } else t = window.setTimeout(look, 900);
    });
    t = window.setTimeout(look, 450);
    return () => { stop = true; clearTimeout(t); };
  }, [job]);

  const speakers = list?.speakers ?? [];
  const on = speakers.filter((s) => !own.off.includes(s.id));
  const flip = (id: string) => save({ off: own.off.includes(id) ? own.off.filter((x) => x !== id) : [...own.off, id] });
  const all = speakers.length > 0 && on.length === speakers.length;

  const begin = (id: number, y: number) => {
    if (press.current || phase !== 'idle') return;
    if (!mic.current) { if (!trouble) setSaid({ bad: false, text: '正在打开麦克风，稍等' }); return; }
    if (!on.length) { setSaid({ bad: true, text: '先选至少一台音箱' }); return; }
    press.current = { id, y, at: Date.now(), away: false };
    const loud = sounding.current;
    if (loud) { music.current = true; here.toggle(); } // this device's own music would be recorded too
    mic.current.begin(loud); // and what was kept from before the press has it in
    buzz(14);
    setFloor(top.current?.offsetHeight ?? 0);
    setSaid(null); setAway(false); // the job before keeps its stop until a new one is taken
    setLeft(list?.max_seconds ?? 60);
    setPhase('live');
  };
  const finish = useCallback(async (drop = false) => {
    const p = press.current, m = mic.current;
    if (!p || !m) return;
    if (drop || p.away) { giveUp(); buzz([8, 40, 8]); setSaid({ bad: false, text: '已取消，按住可以重录' }); return; }
    if (Date.now() - p.at < 350) { giveUp(); setSaid({ bad: false, text: '按住不放，说完再松手' }); return; }
    press.current = null;
    setPhase('sending');
    buzz(10);
    try {
      const sound = await m.end();
      goOn();
      const j = await api.announce(sound, on.map((s) => s.id), own.volume, own.chime);
      if (alive.current) setJob(j);
    } catch (e) {
      goOn();
      if (alive.current) setSaid({ bad: true, text: (e as Error).message });
    }
    if (alive.current) setPhase('idle');
  }, [giveUp, goOn, on, own.volume, own.chime]);
  const ending = useRef(finish);
  ending.current = finish;
  useEffect(() => {
    if (phase !== 'live') return;
    const most = list?.max_seconds ?? 60;
    const t = setInterval(() => {
      const p = press.current;
      if (!p) return;
      const rest = most - (Date.now() - p.at) / 1000;
      setLeft(Math.ceil(rest));
      if (rest <= 0) void ending.current();
    }, 100);
    return () => clearInterval(t);
  }, [phase, list?.max_seconds]);

  const move = (e: React.PointerEvent) => {
    const p = press.current;
    if (p?.id !== e.pointerId) return;
    const is = p.y - e.clientY > UP;
    if (is !== p.away) { p.away = is; setAway(is); buzz(8); }
  };
  const key = (e: React.KeyboardEvent) => {
    if (e.key !== ' ' && e.key !== 'Enter') return;
    e.preventDefault();
    if (!e.repeat) begin(-1, 0);
  };
  const close = () => { if (press.current) void finish(true); else onClose(); }; // Esc while recording takes that back first

  const seconds = (list?.max_seconds ?? 60) - left;
  const playing = !!job && !job.done;
  const failed = job?.done ? job.targets.filter((t) => t.state === 'failed').length : 0;
  const line = phase === 'live' ? (away ? '松手取消' : left <= 10 ? `还能说 ${Math.max(0, left)} 秒` : `正在听 ${Math.floor(seconds / 60)}:${String(Math.max(0, seconds) % 60).padStart(2, '0')}`)
    : phase === 'sending' ? '正在发到音箱…' : playing ? (job.targets.some((t) => t.state === 'playing') ? '正在音箱上播' : '音箱正在准备') : job ? (failed ? (failed === job.targets.length ? '没播成' : '有音箱没播成') : job.targets.every((t) => t.state === 'cancelled') ? '已停止' : '播完了') : trouble ? troubles[trouble][0] : !ready ? '正在打开麦克风' : '按住说话';
  const under = phase === 'live' ? (away ? '移回来继续录' : '松手发送，上滑取消') : phase === 'sending' ? ' ' : trouble && !playing ? troubles[trouble][1] : said?.text ?? (job ? (playing ? ' ' : '按住可以再说一段') : on.length ? `会在${all && on.length > 1 ? `全部 ${on.length} 台音箱` : on.length === 1 ? `「${on[0].name}」` : ` ${on.length} 台音箱`}上播` : ' ');

  const mood: Mood = phase === 'live' ? (away ? 'cancel' : 'live') : trouble && !playing ? 'off' : phase === 'sending' || playing ? 'live' : 'idle';
  const level = () => phase === 'live' ? mic.current?.level ?? 0 : 0.28 + 0.16 * Math.sin(performance.now() / 260);

  const broken = job?.done ? job.targets.find((t) => t.state === 'failed' && t.detail) : undefined;
  const says = broken && phase === 'idle' && !said ? `${broken.name}：${broken.detail}` : under;
  return <>
    <Sheet title="传声" className="announce-sheet" onClose={close}>
      {list && !!list.unavailable ? <div className="empty"><p>{list.unavailable}</p></div> : <div className={`announce is-${phase}${away ? ' is-away' : ''}`}>
        <div className="announce-top" ref={top} style={{ minHeight: phase === 'idle' ? undefined : floor }}>
          {speakers.length > 1 && <div className="announce-head"><span>{on.length ? `播到 ${on.length} 台音箱` : '还没选音箱'}</span><button type="button" disabled={phase !== 'idle'} onClick={() => save({ off: all ? speakers.map((s) => s.id) : [] })}>{all ? '全不选' : '全选'}</button></div>}
          <SpeakerTiles speakers={speakers} label="在哪些音箱上播" has={(x) => !own.off.includes(x.id)} disabled={phase !== 'idle'} flip={(x) => flip(x.id)}
            state={(x) => job?.targets.find((t) => t.device_id === x.id)?.state} note={(x) => { const at = job?.targets.find((t) => t.device_id === x.id); return at ? stateText(at) : x.playing ? '正在放歌' : '空闲'; }} />
          <div className="announce-set tiles">
            <button type="button" className="tile" aria-pressed={own.volume > 0} disabled={phase !== 'idle'} onClick={() => save({ volume: own.volume ? 0 : 45 })}><svg className="tile-mark" viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9.5v5h3.5L12 18.5v-13L7.5 9.5zM15.5 9a4.2 4.2 0 0 1 0 6M18 6.5a7.8 7.8 0 0 1 0 11" /></svg><b>音量</b><small>{own.volume ? `${own.volume}，播完还原` : '跟随音箱'}</small></button>
            <button type="button" className="tile" aria-pressed={own.chime} disabled={phase !== 'idle'} onClick={() => save({ chime: !own.chime })}><svg className="tile-mark" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15zM10 20.5h4" /></svg><b>提示音</b><small>{own.chime ? '开口前响两声' : '关'}</small></button>
            {own.volume > 0 && <input type="range" min={5} max={100} value={own.volume} aria-label="传声音量" disabled={phase !== 'idle'} style={{ '--at': `${(own.volume - 5) / 0.95}%` } as React.CSSProperties} onChange={(e) => save({ volume: Number(e.target.value) })} />}
          </div>
        </div>
        <p className="announce-line" role="status">{line}</p>
        {!(playing && phase === 'idle') && <p className={`announce-under${(said?.bad || broken) && phase === 'idle' ? ' bad' : ''}`}>{says}</p>}
        {trouble && trouble !== 'insecure' && phase === 'idle' && !playing && <button type="button" className="announce-act" onClick={() => void open()}>再试一次</button>}
        {playing && phase === 'idle' && <button type="button" className="announce-act" onClick={() => void api.announceStop(job.id).then(setJob, () => {})}>停止播放</button>}
        <div className="announce-orb">
          <button type="button" className="announce-ball" aria-label="按住说话，松手发送" aria-disabled={!ready || phase === 'sending'}
            onPointerDown={(e) => { if (e.button) return; try { e.currentTarget.setPointerCapture(e.pointerId); } catch { /* already gone */ } begin(e.pointerId, e.clientY); }}
            onPointerMove={move} onPointerUp={(e) => { if (press.current?.id === e.pointerId) void finish(); }} onPointerCancel={(e) => { if (press.current?.id === e.pointerId) void finish(true); }}
            onKeyDown={key} onKeyUp={(e) => { if ((e.key === ' ' || e.key === 'Enter') && press.current?.id === -1) void finish(); }} onBlur={() => { if (press.current?.id === -1) void finish(true); }}
            onClick={(e) => { if (e.detail === 0 && !(e.nativeEvent as PointerEvent).pointerType) { if (press.current) void finish(); else begin(-2, 0); } }} onContextMenu={(e) => e.preventDefault()}>
            <Aurora size={120} mood={mood} level={level} />
          </button>
        </div>
      </div>}
    </Sheet>
    {!list?.unavailable && <Rim mood={mood} level={level} />}
  </>;
}

/** The way in at the end of 更多. */
export function AnnounceButton() {
  const [open, setOpen] = useState(false);
  return <>
    <div className="announce-open" data-open={open || undefined}>
      <button type="button" className="announce-ball" aria-label="传声" aria-describedby="announce-says" aria-expanded={open} onClick={() => setOpen(true)}><Aurora size={104} /></button>
      <b aria-hidden="true">传声</b><small id="announce-says">说一句话，在家里的音箱上播出来</small>
    </div>
    {open && <AnnounceSheet onClose={() => setOpen(false)} />}
  </>;
}

/** The same for a wide screen, small, beside the tabs. */
export function AnnounceTab() {
  const [open, setOpen] = useState(false);
  return <>
    <button type="button" className="announce-tab announce-ball" aria-label="传声" title="传声：说一句话，在音箱上播出来" onClick={() => setOpen(true)}><Aurora size={38} /></button>
    {open && <AnnounceSheet onClose={() => setOpen(false)} />}
  </>;
}
