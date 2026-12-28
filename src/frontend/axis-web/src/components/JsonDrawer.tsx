import { useRef, useState, type ReactNode } from 'react';
import { EditorDrawer } from './common';
import '../roadmaps/roadmaps.css';

type Props<T> = {
  title: string;
  label: string;
  filename: string;
  initial?: string;
  schema: string;
  template: string;
  templateHelp: string;
  prompt?: string;
  instructions: ReactNode;
  extra?: ReactNode;
  close: () => void;
  validate: (draft: string) => Promise<T>;
  review: (preview: T, draft: string, busy: boolean, save: (action: () => Promise<void>) => void) => ReactNode;
};

export function JsonDrawer<T>(props: Props<T>) {
  const { initial = '', schema, template, prompt, close } = props;
  const tabs = ['Editor', 'JSON Schema', 'Template', ...(prompt ? ['Chat prompt'] : [])];
  const [draft, setDraft] = useState(initial);
  const [tab, setTab] = useState('Editor');
  const [preview, setPreview] = useState<T>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const field = useRef<HTMLTextAreaElement>(null);
  const editing = tab === 'Editor';
  const content = editing ? draft : tab === 'Template' ? template : tab === 'Chat prompt' ? prompt! : schema;
  const name = editing ? 'JSON' : tab === 'Template' ? 'template' : tab === 'Chat prompt' ? 'prompt' : 'schema';

  function change(value: string) {
    setDraft(value);
    setPreview(undefined);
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

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not process this document.');
      setPreview(undefined);
    } finally { setBusy(false); }
  }

  return <EditorDrawer open label={props.label} onClose={dismiss}>
    <section className="map-json">
      <header>
        <div><p className="eyebrow">Axis · JSON v1</p><h3>{props.title}</h3></div>
        <button className="secondary-button" disabled={busy} onClick={dismiss}>Close</button>
      </header>
      <div className="map-tabs">
        {tabs.map(t =>
          <button key={t} aria-pressed={tab === t} disabled={busy} onClick={() => { setTab(t); setNotice(''); }}>{t}</button>)}
      </div>
      {editing ? <>
        {props.instructions}
        <label>Open JSON file<input type="file" accept=".json,application/json" disabled={busy} onChange={async event => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (!file || (draft !== initial && !window.confirm('Replace the current draft with this file?'))) return;
          setBusy(true);
          try { change(await file.text()); } catch { setError('Cannot read this file.'); }
          finally { setBusy(false); }
        }} /></label>
        {props.extra}
      </> : <p>{tab === 'Template' ? props.templateHelp :
        tab === 'Chat prompt' ? 'Copy this prompt into your chat and append the job listing and its URL.' :
        'JSON Schema · Draft 2020-12. Use this specification to generate a document, then paste the result into Editor.'}</p>}
      <div className="map-tools">
        <button className="secondary-button" disabled={busy || !content} onClick={copy}>Copy {name}</button>
        {content && <a download={props.filename + (editing ? '.json' : name === 'prompt' ? '.txt' : '.' + name + '.json')}
          href={(name === 'prompt' ? 'data:text/plain,' : 'data:application/json;charset=utf-8,') + encodeURIComponent(content)}>Download {name}</a>}
        {tab === 'Template' && !initial && <button onClick={() => {
          if (!draft || window.confirm('Replace the draft with the template?')) change(template);
        }}>Use template</button>}
      </div>
      {notice && <small role="status">{notice}</small>}
      <textarea key={tab} ref={field} aria-label={editing ? props.label : tab} spellCheck={false}
        readOnly={!editing || busy} value={content} placeholder="Paste JSON here" onChange={e => change(e.target.value)} />
      {editing && error && <p role="alert">{error}</p>}
      {editing && !preview && <button disabled={busy || !draft.trim()} onClick={() => run(async () => setPreview(await props.validate(draft)))}>Validate & preview</button>}
      {editing && preview && props.review(preview, draft, busy, run)}
    </section>
  </EditorDrawer>;
}
