import type { AnnounceSpeaker } from '../api';
import './announce.css';

const SpeakerMark = ({ two }: { two: boolean }) => <svg className="tile-mark" viewBox="0 0 24 24" aria-hidden="true">{two ? <path d="M4 5h6.5v14H4zM13.5 5H20v14h-6.5zM7.25 12.2a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2zM16.75 12.2a1.6 1.6 0 1 1 0 3.2 1.6 1.6 0 0 1 0-3.2zM7.25 8.4h.01M16.75 8.4h.01" /> : <path d="M8.5 3.5h7a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2h-7a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2zM12 11a2.9 2.9 0 1 1 0 5.8 2.9 2.9 0 0 1 0-5.8zM12 7.2h.01" />}</svg>;

/** Speakers to tick. Their number decides the shape: one or very many lie as rows, a few stand as blocks. */
export function SpeakerTiles({ speakers, label, has, note, state, disabled, flip }: {
  speakers: AnnounceSpeaker[]; label: string; has: (s: AnnounceSpeaker) => boolean; note: (s: AnnounceSpeaker) => string;
  state?: (s: AnnounceSpeaker) => string | undefined; disabled?: boolean; flip: (s: AnnounceSpeaker) => void;
}) {
  const n = speakers.length;
  return <div className="announce-who tiles" data-n={n > 6 ? 'many' : n} role="group" aria-label={label}>
    {speakers.map((s) => <button key={s.id} type="button" className="tile" aria-pressed={has(s)} data-state={state?.(s)} disabled={disabled} onClick={() => flip(s)}>
      <SpeakerMark two={s.stereo} /><i className="tile-tick" aria-hidden="true"><svg viewBox="0 0 16 16"><path d="M4 8.4l2.7 2.7L12 5.6" /></svg></i>
      <b>{s.name}</b><small>{note(s)}</small>
    </button>)}
  </div>;
}
