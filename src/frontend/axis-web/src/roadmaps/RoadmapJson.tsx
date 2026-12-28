import { useState } from 'react';
import { api } from '../api';
import { JsonDrawer } from '../components/JsonDrawer';
import type { Goal, Roadmap } from '../types';
import schema from './roadmap.schema.json?raw';
import template from './roadmap.template.json?raw';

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
  const body = (document: string) => ({ document, roadmapId: roadmap?.id, revision: roadmap?.revision });
  return <JsonDrawer<Preview> title={roadmap ? 'Edit ' + roadmap.title : 'Import roadmap'} label="Roadmap JSON"
    filename="roadmap" initial={initial} schema={schema} template={template} close={close}
    templateHelp="Example roadmap with four connected nodes. Use null for goals and dates you have not set."
    instructions={<p>{roadmap ? 'Keep each existing key to preserve the node. Omitted nodes are removed after confirmation.' : 'Paste JSON or choose a file to create a separate roadmap. The template includes parallel branches.'} Array order sets the node order.</p>}
    extra={goals.length > 0 && <details><summary>Goal IDs for this database</summary>
          {goals.map(goal => <p key={goal.id}>{goal.title} · <code>{goal.id}</code></p>)}
        </details>}
    validate={draft => api.post('/api/roadmaps/json', { ...body(draft), commit: false })}
    review={(preview, draft, busy, save) => <RoadmapReview preview={preview} draft={draft} busy={busy} roadmap={roadmap}
      submit={() => save(async () => saved(await api.post<Roadmap>('/api/roadmaps/json', {
        ...body(draft), commit: true, confirmRemoved: preview.removed.map(item => item.id)
      })))} />}
  />;
}

function RoadmapReview({ preview, roadmap, draft, busy, submit }: {
  preview: Preview; roadmap?: Roadmap; draft: string; busy: boolean; submit: () => void;
}) {
  const [confirmed, setConfirmed] = useState(false);
  return <>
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
    <button disabled={busy || (!!preview.removed.length && !confirmed)} onClick={submit}>
      {roadmap ? 'Apply changes' : 'Create roadmap'}
    </button>
  </>;
}
