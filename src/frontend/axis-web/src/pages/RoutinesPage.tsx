import { useEffect, useState } from 'react';
import { api } from '../api';
import { localDateKey } from '../lib/format';
import type { Goal } from '../types';
import './routines.css';

type Routine = {
  id: string; revision?: string; title: string; description: string; steps: string[];
  goalId: string | null; milestoneId: string | null; points: number; archived: boolean;
};
type Entry = { routineId: string; title: string; day: string; checkedSteps: number[]; completed: boolean; awarded: number };
type Data = { routines: Routine[]; days: Entry[] };
const blank: Routine = { id: '', title: '', description: '', steps: [], goalId: null, milestoneId: null, points: 0, archived: false };
const today = () => localDateKey(new Date().toISOString());
const read = (day: string) => api.get<Data>('/api/routines?day=' + day);

export function RoutinesPage({ goals, refreshGoals }: { goals: Goal[]; refreshGoals: () => Promise<void> }) {
  const [day, setDay] = useState(today);
  const [data, setData] = useState<Data>();
  const [draft, setDraft] = useState<Routine>();
  const [archive, setArchive] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    const tick = () => setDay(today());
    const timer = window.setInterval(tick, 15000);
    window.addEventListener('focus', tick);
    return () => { clearInterval(timer); window.removeEventListener('focus', tick); };
  }, []);

  useEffect(() => {
    let active = true;
    setData(undefined);
    read(day).then(result => { if (active) setData(result); })
      .catch(e => { if (active) setError(String(e)); });
    return () => { active = false; };
  }, [day]);

  async function save(action: () => Promise<Partial<Entry>>) {
    setBusy(true);
    setError('');
    try {
      const result = await action();
      if (draft?.archived) setArchive(false);
      setDraft(undefined);
      setData(await read(today()));
      if (result.awarded) await refreshGoals();
    } catch (e) {
      setError(String(e));
    } finally {
      setBusy(false);
    }
  }

  const routines = data?.routines.filter(r => r.archived === archive) ?? [];
  const completed = data?.days.filter(d => d.completed) ?? [];
  const entries = new Map(data?.days.filter(d => d.day === day).map(d => [d.routineId, d]));
  const goal = goals.find(g => g.id === draft?.goalId && g.status === 'Active');
  const needsStage = goal && !['Manual', 'MetricBased', 'CountBased'].includes(goal.progressType) && goal.milestones.length > 0;
  const original = data?.routines.find(r => r.id === draft?.id);
  const edit = (r: Routine) => {
    setDraft(r);
    setError('');
    window.scrollTo(0, 0);
  };

  return <section className="routines">
    <header className="collection-header">
      <div><p className="eyebrow">On your own schedule</p><h3>{completed.filter(d => d.day === day).length} completed today</h3></div>
      <div className="routine-actions">
        <button className="secondary" disabled={busy || !!draft} onClick={() => setArchive(!archive)}>{archive ? 'Active routines' : 'Archive'}</button>
        <button disabled={busy || !!draft} onClick={() => { setArchive(false); edit(blank); }}>+ New routine</button>
      </div>
    </header>
    {error && <div role="alert">{error} <button onClick={() => window.location.reload()}>Refresh</button></div>}
    {draft && <form className="routine-panel" onSubmit={event => {
      event.preventDefault();
      const body = { ...draft, archived: false, milestoneId: needsStage && draft.points > 0 ? draft.milestoneId : null,
        steps: draft.steps.map(s => s.trim()).filter(Boolean) };
      void save(() => draft.id ? api.put('/api/routines/' + draft.id, body) : api.post('/api/routines', body));
    }}>
      <h3>{draft.id ? 'Edit routine' : 'New routine'}</h3>
      <label>Name<input required autoFocus placeholder="Skin care" value={draft.title} onChange={e => setDraft({ ...draft, title: e.target.value })} /></label>
      <label>Description<textarea rows={2} value={draft.description} onChange={e => setDraft({ ...draft, description: e.target.value })} /></label>
      <label>Steps · one per line<textarea required rows={5} placeholder={'Cleanse\nApply serum\nMoisturize'} value={draft.steps.join('\n')} onChange={e => setDraft({ ...draft, steps: e.target.value.split('\n') })} /></label>
      {original && original.steps.join('\n') !== draft.steps.join('\n') && <small>Changing steps resets unfinished checklists. Completed days stay recorded.</small>}
      <label>Goal (optional)<select value={draft.goalId ?? ''} onChange={e => setDraft({ ...draft, goalId: e.target.value || null, milestoneId: null, points: 0 })}>
        <option value="">No goal</option>
        {draft.goalId && !goal && <option value={draft.goalId} disabled>Unavailable · choose another goal</option>}
        {goals.filter(g => g.status === 'Active').map(g => <option key={g.id} value={g.id}>{g.title}</option>)}
      </select></label>
      {goal && <label>Points per completion · capped at target<input type="number" min="0" step="any" required value={draft.points} onChange={e => setDraft({ ...draft, points: Number(e.target.value) })} /></label>}
      {needsStage && draft.points > 0 && <label>Reward milestone<select required value={draft.milestoneId ?? ''} onChange={e => setDraft({ ...draft, milestoneId: e.target.value })}>
        <option value="">Choose milestone</option>
        {goal.milestones.filter(m => m.status === 'Active').map(m => <option key={m.id} value={m.id}>{m.title}</option>)}
      </select></label>}
      <div className="routine-actions">
        <button disabled={busy}>{draft.archived ? 'Restore' : 'Save routine'}</button>
        <button type="button" className="secondary" disabled={busy} onClick={() => setDraft(undefined)}>Cancel</button>
        {draft.id && !draft.archived && <button type="button" className="secondary" disabled={busy} onClick={() => void save(() => api.put('/api/routines/' + draft.id, { ...original, archived: true }))}>Archive routine</button>}
      </div>
    </form>}
    {!data && !error && <p>Loading routines…</p>}
    {data && !draft && !routines.length && <p>{archive ? 'No archived routines.' : 'Create a routine, then check off each step whenever you like. Finish all steps to count it once today.'}</p>}
    {!draft && <div className="routine-grid">{routines.map(r => {
      const entry = entries.get(r.id);
      const checked = entry?.checkedSteps ?? [];
      const percent = entry?.completed ? 100 : Math.floor(100 * checked.length / r.steps.length);
      const linked = goals.find(g => g.id === r.goalId);
      return <article key={r.id} className="routine-panel">
        <header><div><p className="eyebrow">{completed.filter(d => d.routineId === r.id).length} days completed</p><h3>{r.title}</h3></div>
          {!archive && <strong className="routine-ring" style={{ backgroundImage: 'conic-gradient(var(--success) ' + percent + '%, var(--line) 0)' }}><span>{percent}%</span></strong>}
        </header>
        {r.description && <p>{r.description}</p>}
        {r.goalId && <small>{linked?.title ?? 'Goal unavailable'} · up to +{r.points}</small>}
        {entry?.completed ? <strong className="routine-done">✓ Completed today{entry.awarded > 0 && ' · +' + entry.awarded}</strong> :
          r.steps.map((step, index) => <label className="routine-step" key={index}>
            <input type="checkbox" checked={checked.includes(index)} disabled={busy || archive} onChange={e => {
              if (today() !== day) { setDay(today()); return; }
              const checkedSteps = e.target.checked ? [...checked, index] : checked.filter(i => i !== index);
              void save(() => api.put('/api/routines/' + r.id + '/check', { revision: r.revision, day, checkedSteps }));
            }} />
            <span>{step}</span>
          </label>)}
        <button className="secondary" disabled={busy} onClick={() => edit(r)}>{archive ? 'Review & restore' : 'Edit'}</button>
      </article>;
    })}</div>}
    <Timeline entries={completed} day={day} />
  </section>;
}

function Timeline({ entries, day }: { entries: Entry[]; day: string }) {
  const [offset, setOffset] = useState(0);
  const dates = Array.from({ length: 7 }, (_, index) => {
    const date = new Date(day + 'T12:00:00');
    date.setDate(date.getDate() - offset - 6 + index);
    return localDateKey(date.toISOString());
  });
  const week = dates.map(date => entries.filter(e => e.day === date));
  const peak = Math.max(1, ...week.map(rows => rows.length));
  return <section className="routine-panel">
    <header><div><p className="eyebrow">Timeline · {dates[0]} – {dates[6]}</p>
      <h3>{week.flat().length} completions · {week.filter(rows => rows.length).length} active days</h3></div>
      <div className="routine-actions">
        <button className="secondary" aria-label="Previous week" onClick={() => setOffset(offset + 7)}>←</button>
        <button className="secondary" aria-label="Next week" disabled={!offset} onClick={() => setOffset(offset - 7)}>→</button>
      </div>
    </header>
    <div className="routine-week">{week.map((rows, i) => <div key={dates[i]}>
      <strong>{rows.length}</strong><i style={{ height: 4 + rows.length / peak * 74 }} />
      <small>{dates[i].slice(8)}.{dates[i].slice(5, 7)}</small>
    </div>)}</div>
    {week.map((rows, i) => rows.length > 0 && <details key={dates[i]}>
      <summary>{dates[i]} · {rows.length} completed</summary>
      <ul>{rows.map(e => <li key={e.routineId}>{e.title}{e.awarded > 0 && ' · +' + e.awarded}</li>)}</ul>
    </details>)}
  </section>;
}
