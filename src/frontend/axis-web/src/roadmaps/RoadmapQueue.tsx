import { useState } from 'react';
import { localDateKey } from '../lib/format';
import type { RoadmapItem } from '../types';

export function RoadmapQueue({ items, select }: { items: RoadmapItem[]; select: (id: string) => void }) {
  const [filter, setFilter] = useState<'Ready' | 'Blocked' | 'Overdue'>();
  const today = localDateKey(new Date().toISOString());
  const open = items.filter(item => item.status === 'Planned' || item.status === 'InProgress');
  const pending = new Map(open.map(item => [item.id, item.title]));
  const rows = open.map(item => ({
    item, blockers: (item.dependencyIds ?? []).filter(id => pending.has(id)).map(id => pending.get(id))
  })).sort((a, b) => (a.item.targetDate ?? '9999').localeCompare(b.item.targetDate ?? '9999'));
  const groups = {
    Ready: rows.filter(row => !row.blockers.length),
    Blocked: rows.filter(row => row.blockers.length),
    Overdue: rows.filter(row => row.item.targetDate && row.item.targetDate < today)
  };
  if (!open.length) return null;
  return <section className="map-queue" aria-label="Next steps">
    <div className="map-tools">
      <strong>Next steps</strong>
      {(['Ready', 'Blocked', 'Overdue'] as const).map(label =>
        <button key={label} className="secondary-button" aria-pressed={label === filter}
          onClick={() => setFilter(filter === label ? undefined : label)}>{label} · {groups[label].length}</button>)}
    </div>
    {filter && <div className="map-queue-list">
      {!groups[filter].length && <small>No nodes in this group.</small>}
      {groups[filter].map(({ item, blockers }) => <button key={item.id} className="secondary-button" onClick={() => select(item.id)}>
        <strong>{item.title}</strong>
        <small>{blockers.length ? 'Waiting for ' + blockers.join(', ') : 'Ready to work on'}{item.targetDate && ' · Due ' + item.targetDate}</small>
      </button>)}
    </div>}
  </section>;
}
