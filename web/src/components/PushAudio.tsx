import { useEffect, useRef, useState } from 'react';
import { api, type ApiError, type AnnounceSpeaker, type PushConfig, type PushStatus } from '../api';
import { Setting, SoundInIcon, type Light } from './Setting';
import { SpeakerTiles } from './SpeakerTiles';

const clean = (s: PushStatus): PushConfig => ({ enabled: s.enabled, speakers: s.speakers, max_volume: s.max_volume, quiet_from: s.quiet_from, quiet_to: s.quiet_to, hosts: s.hosts });
const DAY = 24 * 60, QUARTER = 15; // the quiet hours move in quarters of an hour
const minutes = (t: string) => { const [h, m] = t.split(':').map(Number); return h * 60 + m; };
const clock = (m: number) => `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`;

const place = (m: number) => (m + DAY / 2) % DAY; // the bar runs from noon to noon: a night lies on it in one piece

/** A day with the quiet part lit; either end can be dragged. */
function QuietHours({ from, to, onChange }: { from: string; to: string; onChange: (from: string, to: string) => void }) {
  const bar = useRef<HTMLDivElement>(null);
  const held = useRef<0 | 1 | null>(null);
  const ends = [minutes(from), minutes(to)] as const;
  const put = (which: 0 | 1, m: number) => {
    const v = ((Math.round(m / QUARTER) * QUARTER) % DAY + DAY) % DAY;
    if (v !== ends[1 - which]) onChange(which ? from : clock(v), which ? clock(v) : to);
  };
  const at = (e: React.PointerEvent) => { const r = bar.current!.getBoundingClientRect(); return Math.max(0, Math.min(DAY - QUARTER, (e.clientX - r.left) / r.width * DAY)); };
  const spots = [place(ends[0]), place(ends[1])] as const;
  const down = (e: React.PointerEvent) => {
    const m = at(e);
    held.current = Math.abs(m - spots[0]) <= Math.abs(m - spots[1]) ? 0 : 1;
    e.currentTarget.setPointerCapture(e.pointerId);
    put(held.current, m + DAY / 2);
  };
  const part = (a: number, b: number, edge: string) => b > a && <span className={edge} style={{ left: `${a / DAY * 100}%`, width: `${(b - a) / DAY * 100}%` }} />;
  return <div className="push-night">
    <div className="push-hours"><input type="time" aria-label="免打扰开始" value={from} onChange={(e) => e.target.value && e.target.value !== to && onChange(e.target.value, to)} /><span>{ends[0] > ends[1] ? '到次日' : '到'}</span><input type="time" aria-label="免打扰结束" value={to} onChange={(e) => e.target.value && e.target.value !== from && onChange(from, e.target.value)} /></div>
    <div className="push-day" ref={bar} onPointerDown={down} onPointerMove={(e) => { if (held.current !== null) put(held.current, at(e) + DAY / 2); }} onPointerUp={() => { held.current = null; }} onPointerCancel={() => { held.current = null; }}>
      {spots[0] < spots[1] ? part(spots[0], spots[1], '') : <>{part(0, spots[1], 'left')}{part(spots[0], DAY, 'right')}</>}
      {([0, 1] as const).map((i) => <button key={i} type="button" role="slider" aria-label={i ? '结束时间' : '开始时间'} aria-valuemin={0} aria-valuemax={DAY} aria-valuenow={ends[i]} aria-valuetext={i ? to : from} style={{ left: `${spots[i] / DAY * 100}%` }}
        onKeyDown={(e) => { const d = e.key === 'ArrowRight' || e.key === 'ArrowUp' ? QUARTER : e.key === 'ArrowLeft' || e.key === 'ArrowDown' ? -QUARTER : 0; if (d) { e.preventDefault(); put(i, ends[i] + d); } }} />)}
    </div>
    <div className="push-marks" aria-hidden="true"><span>12</span><span>18</span><span>0</span><span>6</span><span>12</span></div>
  </div>;
}

/** Lets other programs play an audio address on the speakers. */
export function PushAudioCard({ onLight }: { onLight: (l: Light) => void }) {
  const [st, setSt] = useState<PushStatus | null>(null);
  const [form, setForm] = useState<PushConfig | null>(null);
  const [speakers, setSpeakers] = useState<AnnounceSpeaker[]>([]);
  const [token, setToken] = useState('');
  const [asking, setAsking] = useState(false);
  const [host, setHost] = useState('');
  const [mode, setMode] = useState<'interrupt' | 'play'>('interrupt');
  const [copied, setCopied] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const timer = useRef(0);
  const turn = useRef(0); // only the last answer counts
  const queue = useRef<Promise<void>>(Promise.resolve()); // one save at a time, in order
  const waiting = useRef<((ok: boolean) => void) | null>(null);
  const last = useRef<PushStatus | null>(null);
  const take = (s: PushStatus) => { last.current = s; setSt(s); setForm(clean(s)); };
  useEffect(() => {
    api.pushSettings().then(take).catch(() => {});
    api.announceTargets().then((l) => setSpeakers(l.speakers)).catch(() => {});
  }, []);
  const light: Light = !st?.enabled ? 'off' : st.has_token ? 'ok' : 'warn';
  useEffect(() => { onLight(light); }, [light, onLight]);

  // Every change is kept at once; a slider waits until the hand rests. Saves go one after
  // another and only the latest draft is written: an older one never lands after a newer one.
  const change = (x: Partial<PushConfig>, wait = 0) => {
    if (!form) return Promise.resolve(false);
    const next = { ...form, ...x }, mine = ++turn.current;
    setForm(next); setError('');
    clearTimeout(timer.current);
    waiting.current?.(false);
    return new Promise<boolean>((done) => {
      waiting.current = done;
      timer.current = window.setTimeout(() => {
        waiting.current = null;
        queue.current = queue.current.then(() => {
          if (mine !== turn.current) return done(false);
          // Every answer that saved is what the server has now, even one a newer draft passed:
          // a later failure falls back to it, not to what was there before it.
          return api.setPush(next).then((s) => { if (mine === turn.current) take(s); else { last.current = s; setSt(s); } done(true); }, (e: ApiError) => {
            if (mine === turn.current) {
              setError(e.message);
              if (last.current) setForm(clean(last.current));
            }
            done(false);
          });
        });
      }, wait);
    });
  };
  const toggle = async (on: boolean) => {
    setBusy(true);
    if (await change({ enabled: on }) && !on) setToken('');
    setBusy(false);
  };
  const make = async () => {
    setBusy(true); setError('');
    try { const r = await api.pushToken(); setToken(r.token); setAsking(false); setSt((s) => s && { ...s, has_token: true }); } catch (e) { setError((e as ApiError).message); } finally { setBusy(false); }
  };
  const copy = async (what: string, text: string) => { try { await navigator.clipboard.writeText(text); setCopied(what); window.setTimeout(() => setCopied(''), 1600); } catch { setError('浏览器不让复制，请手动选中复制'); } };
  const copier = (what: string, text: string, main = false) => <button type="button" className={`push-act${main ? ' main' : ''}`} onClick={() => void copy(what, text)}>{copied === what ? '已复制' : '复制'}</button>;

  const has = (s: AnnounceSpeaker) => !form?.speakers.length || form.speakers.includes(s.id);
  const flip = (s: AnnounceSpeaker) => {
    const now = speakers.filter((x) => (x.id === s.id ? !has(x) : has(x))).map((x) => x.id);
    if (!now.length) { setError('至少留一台音箱；不想再收推送就关掉上面的开关'); return; }
    change({ speakers: now.length === speakers.length ? [] : now });
  };
  const add = () => {
    const more = host.split(/[\s,，]+/).filter(Boolean);
    if (form && more.length) { change({ hosts: [...new Set([...form.hosts, ...more])] }); setHost(''); }
  };
  const address = `${location.origin}/api/push`;
  // Made as JSON first (a name with quotes or backslashes stays valid), then quoted for the shell.
  const body = JSON.stringify({ speakers: [speakers.find(has)?.name ?? '音箱名字'], url: `https://example.com/${mode === 'play' ? 'news' : 'ding'}.mp3`, title: mode === 'play' ? '早间播客' : '门铃', mode }, null, 2);
  const example = `curl ${address} \\\n  -H "Authorization: Bearer ${token || '你的令牌'}" \\\n  -H "Content-Type: application/json" \\\n  -d '${body.replaceAll("'", "'\\''")}'`;
  const quiet = !!form?.quiet_from;
  // Typed and shown in this device's time; the NAS keeps and applies them in its own.
  const shift = st?.clock ? -new Date().getTimezoneOffset() - st.clock.offset_min : 0;
  const local = (nas: string) => clock(((minutes(nas) + shift) % DAY + DAY) % DAY);
  const nasTime = (here: string) => clock(((minutes(here) - shift) % DAY + DAY) % DAY);
  return (
    <Setting id="push" icon={<SoundInIcon />} title="推送音频" says="让别的程序把一个音频网址推到音箱上播，比如提醒、门铃、播客" light={light}
      state={!st ? undefined : !st.enabled ? '已关闭' : st.has_token ? '已启用' : '还没有令牌'}
      toggle={{ on: !!st?.enabled, onToggle: (on) => void toggle(on), busy, disabled: !st, label: '启用推送音频' }}>
      {st?.enabled && form && <div className="push">
        {error && <p className="field-error" role="alert">{error}</p>}
        <section>
          <div className="push-list">
            <div className="push-line"><div><small>推送地址</small><code>{address}</code></div>{copier('address', address)}</div>
            {token ? <div className="push-line fresh"><div><small>新令牌，只显示这一次</small><code>{token}</code></div>{copier('token', token, true)}</div>
              : asking ? <div className="push-line"><div><small>换新后旧令牌立即失效，用它的程序都要重新填</small></div><button type="button" className="push-act" onClick={() => setAsking(false)}>取消</button><button type="button" className="push-act bad" disabled={busy} onClick={() => void make()}>换新</button></div>
                : <div className="push-line"><div><small>令牌</small><code>{st.has_token ? 'tfpush_••••••••' : '还没有生成'}</code></div><button type="button" className={`push-act${st.has_token ? '' : ' main'}`} disabled={busy} onClick={() => (st.has_token ? setAsking(true) : void make())}>{st.has_token ? '换新' : '生成'}</button></div>}
          </div>
          <p className="push-says">令牌只能推音频，看不到也改不了别的东西。</p>
        </section>
        {speakers.length > 0 && <section>
          <h3 className="push-title">能推到的音箱{speakers.length > 1 && (form.speakers.length ? <button type="button" onClick={() => change({ speakers: [] })}>全选</button> : <span>全部，以后新添的也算</span>)}</h3>
          <SpeakerTiles speakers={speakers} label="能推到的音箱" has={has} note={(s) => (has(s) ? '可以推' : '不接收')} flip={flip} />
        </section>}
        <section>
          <h3 className="push-title">插播音量上限<output>{form.max_volume || '不限'}</output></h3>
          <input className="push-level" type="range" min={5} max={100} step={5} value={form.max_volume || 100} aria-label="插播音量上限" aria-valuetext={form.max_volume ? String(form.max_volume) : '不限'} style={{ '--at': `${((form.max_volume || 100) - 5) / 0.95}%` } as React.CSSProperties} onChange={(e) => change({ max_volume: Number(e.target.value) % 100 }, 400)} />
          <p className="push-says">推送的一方要求再响，也不会超过这里。拉到最右是不限。</p>
        </section>
        <section>
          <h3 className="push-title">免打扰<button type="button" className="switch" role="switch" aria-checked={quiet} aria-label="免打扰" onClick={() => void change(quiet ? { quiet_from: '', quiet_to: '' } : { quiet_from: nasTime('23:00'), quiet_to: nasTime('07:00') })}><span /></button></h3>
          {quiet ? <><QuietHours from={local(form.quiet_from)} to={local(form.quiet_to)} onChange={(f, t) => void change({ quiet_from: nasTime(f), quiet_to: nasTime(t) }, 400)} />
            {shift !== 0 && <p className="push-says">按你这台设备的时间填。NAS 不在你这个时区，会存成它的 {form.quiet_from}–{form.quiet_to} 执行{st?.clock?.offset_min === 0 ? '；NAS 用的是 UTC，多半是容器没设 TZ，在 compose.yaml 里加上 TZ 就不用换算了' : ''}。</p>}</> : <p className="push-says">打开后可以选一段时间，这段时间里的推送一律不播。</p>}
        </section>
        <section>
          <h3 className="push-title">允许的内网地址</h3>
          <div className="push-list">
            {form.hosts.map((h) => <div className="push-line" key={h}><div><code>{h}</code></div><button type="button" className="push-act bare" aria-label={`移除 ${h}`} onClick={() => change({ hosts: form.hosts.filter((x) => x !== h) })}>×</button></div>)}
            <form className="push-line" onSubmit={(e) => { e.preventDefault(); add(); }}><input value={host} aria-label="内网地址和端口" placeholder="地址和端口，如 192.168.1.10:8123" spellCheck={false} autoCapitalize="off" autoCorrect="off" onChange={(e) => setHost(e.target.value)} /><button type="submit" className="push-act" disabled={!host.trim()}>添加</button></form>
          </div>
          <p className="push-says">公网上的音频可以直接推。音频放在家里的设备上，要先把它的地址和端口加进来，免得有人借推送打探家里的网络。Home Assistant 放音频也按这份名单。</p>
        </section>
        <section>
          <h3 className="push-title">怎么推</h3>
          <div className="rate-seg" role="group" aria-label="播放方式">{([['interrupt', '插播'], ['play', '像放歌一样']] as const).map(([m, name]) => <button key={m} type="button" className={`seg ${mode === m ? 'on' : ''}`} aria-pressed={mode === m} onClick={() => setMode(m)}>{name}</button>)}</div>
          <div className="push-code"><pre>{example}</pre><footer><span>{mode === 'play' ? '从头播到尾，会换掉正在放的歌' : '先停下正在放的歌，播完接着放'}</span>{copier('example', example)}</footer></div>
        </section>
      </div>}
      {!st?.enabled && error && <p className="field-error" role="alert">{error}</p>}
    </Setting>
  );
}
