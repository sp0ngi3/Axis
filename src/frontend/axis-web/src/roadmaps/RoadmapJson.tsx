import { useRef, useState } from 'react';
import { api } from '../api';
import { EditorDrawer } from '../components/common';
import type { Goal, Roadmap } from '../types';
import schema from './roadmap.schema.json?raw';
import template from './roadmap.template.json?raw';
import './roadmaps.css';

type Preview = {
  title: string; isArchived: boolean; added: number;
  removed: { id: string; title: string; status: string }[];
  items: { key: string; title: string; status: string; dependsOn: string[]; goal: string | null; targetDate: string | null }[];
};
type Props = { roadmap?: Roadmap; goals: Goal[]; close: () => void; saved: (map: Roadmap) => void };

function documentFor(map: Roadmap) {
  return {
    version: 1, title: map.title, description: map.description, color: map.color,
    layoutDirection: map.layoutDirection, isArchived: map.isArchived,
    items: map.items.map(i => ({
      key: i.id, title: i.title, description: i.description, status: i.status,
      goalId: i.goalId ?? null, targetDate: i.targetDate ?? null, dependsOn: i.dependencyIds ?? []
    }))
  };
}

type Document = ReturnType<typeof documentFor>;

function changedFields<T extends object>(before: T, after: T, ignore?: keyof T) {
  return (Object.keys(before) as (keyof T)[])
    .filter(key => key !== ignore && JSON.stringify(before[key]) !== JSON.stringify(after[key]))
    .join(', ');
}

function Changes({ roadmap, draft }: { roadmap: Roadmap; draft: string }) {
  const before = documentFor(roadmap);
  const after: Document = JSON.parse(draft);
  const fields = changedFields(before, after, 'items');
  const original = new Map(before.items.map((item, index) => [item.key, { item, index }]));
  const changes = after.items.map((item, index) => {
    const previous = original.get(item.key);
    const details = previous
      ? [changedFields(previous.item, item), previous.index !== index && 'order'].filter(Boolean).join(', ')
      : 'New node';
    return details && <li key={item.key}>{previous?.item.title ?? item.title} · {details}</li>;
  }).filter(Boolean);
  return <details open>
    <summary>Changes to {roadmap.title}</summary>
    {fields && <p>Roadmap · {fields}</p>}
    {changes.length > 0 && <ul>{changes}</ul>}
    {!fields && !changes.length && <p>No fields changed on retained nodes.</p>}
  </details>;
}

export function RoadmapJson({ roadmap, goals, close, saved }: Props) {
  const [initial] = useState(() => roadmap ? JSON.stringify(documentFor(roadmap), null, 2) : '');
  const [draft, setDraft] = useState(initial);
  const [tab, setTab] = useState<'Editor' | 'JSON Schema' | 'Template'>('Editor');
  const [preview, setPreview] = useState<Preview>();
  const [confirmed, setConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const field = useRef<HTMLTextAreaElement>(null);
  const editing = tab === 'Editor';
  const content = editing ? draft : tab === 'Template' ? template : schema;
  const name = editing ? 'JSON' : tab === 'Template' ? 'template' : 'schema';

  function change(value: string) {
    setDraft(value);
    setPreview(undefined);
    setConfirmed(false);
    setError('');
    setNotice('');
    setTab('Editor');
  }

  function dismiss() {
    if (!busy && (draft === initial || window.confirm('Discard your unsaved JSON draft?'))) close();
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(content);
      setNotice('Copied to clipboard.');
    } catch {
      field.current?.focus();
      field.current?.select();
      setNotice('Text selected. Use the Copy command on your device.');
    }
  }

  async function submit(commit: boolean) {
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const body = { document: draft, roadmapId: roadmap?.id, revision: roadmap?.revision, commit };
      if (commit && preview) {
        saved(await api.post<Roadmap>('/api/roadmaps/json', {
          ...body, confirmRemoved: confirmed ? preview.removed.map(item => item.id) : []
        }));
      } else {
        setPreview(await api.post<Preview>('/api/roadmaps/json', body));
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not process this document.');
    } finally { setBusy(false); }
  }

  return <EditorDrawer open label="Roadmap JSON" onClose={dismiss}>
    <section className="map-json">
      <header>
        <div><p className="eyebrow">Axis · JSON v1</p><h3>{roadmap ? 'Edit ' + roadmap.title : 'Import roadmap'}</h3></div>
        <button className="secondary-button" disabled={busy} onClick={dismiss}>Close</button>
      </header>
      <div className="map-tabs">
        {(['Editor', 'JSON Schema', 'Template'] as const).map(t =>
          <button key={t} aria-pressed={tab === t} disabled={busy} onClick={() => { setTab(t); setNotice(''); }}>{t}</button>)}
      </div>
      {editing ? <>
        <p>{roadmap ? 'Keep each existing key to preserve the node. Omitted nodes are removed after confirmation.' : 'Paste JSON or choose a file to create a separate roadmap. The template includes parallel branches.'} Array order sets the node order.</p>
        <label>Open JSON file<input type="file" accept=".json,application/json" disabled={busy} onChange={async event => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (!file || (draft !== initial && !window.confirm('Replace the current draft with this file?'))) return;
          setBusy(true);
          try { change(await file.text()); } catch { setError('Cannot read this file.'); }
          finally { setBusy(false); }
        }} /></label>
        {goals.length > 0 && <details><summary>Goal IDs for this database</summary>
          {goals.map(goal => <p key={goal.id}>{goal.title} · <code>{goal.id}</code></p>)}
        </details>}
      </> : <p>{tab === 'Template' ? 'Example roadmap with four connected nodes. Use null for goals and dates you have not set.' :
        'JSON Schema · Draft 2020-12. Use this specification to generate a document, then paste the result into Editor.'}</p>}
      <div className="map-tools">
        <button className="secondary-button" disabled={busy || !content} onClick={copy}>Copy {name}</button>
        {content && <a download={editing ? 'roadmap.json' : 'roadmap.' + name + '.json'}
          href={'data:application/json;charset=utf-8,' + encodeURIComponent(content)}>Download {name}</a>}
        {tab === 'Template' && !roadmap && <button onClick={() => {
          if (!draft || window.confirm('Replace the draft with the template?')) change(template);
        }}>Use template</button>}
      </div>
      {notice && <small role="status">{notice}</small>}
      <textarea key={tab} ref={field} aria-label={editing ? 'Roadmap JSON' : tab} spellCheck={false}
        readOnly={!editing || busy} value={content} placeholder="Paste your roadmap JSON here" onChange={e => change(e.target.value)} />
      {editing && error && <p role="alert">{error}</p>}
      {editing && !preview && <button disabled={busy || !draft.trim()} onClick={() => submit(false)}>Validate & preview</button>}
      {editing && preview && <>
        <div className="map-review">
          <h3>{preview.title}{preview.isArchived && ' · Archived'}</h3>
          <strong>{preview.items.length} nodes · {preview.added} new · {preview.removed.length} removed</strong>
          {roadmap && <Changes roadmap={roadmap} draft={draft} />}
          <ol>{preview.items.map(item => <li key={item.key}>
            <strong>{item.title}</strong>
            <small>{[item.status, item.targetDate, item.goal].filter(Boolean).join(' · ')}</small>
            {item.dependsOn.length > 0 && <small>After {item.dependsOn.map(key => preview.items.find(i => i.key === key)?.title).join(', ')}</small>}
          </li>)}</ol>
          {preview.removed.length > 0 && <>
            <strong>These nodes will be deleted</strong>
            <ul>{preview.removed.map(i => <li key={i.id}>{i.title} · {i.status}</li>)}</ul>
            <label><input type="checkbox" checked={confirmed} onChange={e => setConfirmed(e.target.checked)} /> Delete the listed nodes and their connections</label>
          </>}
        </div>
        <button disabled={busy || (!!preview.removed.length && !confirmed)} onClick={() => submit(true)}>
          {roadmap ? 'Apply changes' : 'Create roadmap'}
        </button>
      </>}
    </section>
  </EditorDrawer>;
}
