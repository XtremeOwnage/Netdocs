// Stylesheets: site-wide CSS (extraCss), page stylesheets (page.css next to page.md) and shared files listed in extra_css.
import { useEffect, useRef, useState } from 'preact/hooks';
import { api, formatBytes, type StylesheetDocument, type StylesheetInfo } from '../shared/api';
import { CodeEditor, Field, Loading, Modal, confirmAction, useAction, useLoad } from './ui';
import { navigate } from './router';

/** Shows unsaved CSS in a preview frame: the file's <link> is turned off and the text goes in a <style> after it. */
export function applyCssPreview(frame: HTMLIFrameElement | null, path: string, text: string | null) {
  const doc = frame?.contentDocument;
  if (!doc?.head) return;
  const id = 'ndcms-css-' + path.replace(/[^a-z0-9]+/gi, '-');
  const links = [...doc.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]')].filter((l) => {
    try { return new URL(l.href).pathname.replace(/^\//, '') === path; } catch { return false; }
  });
  let style = doc.getElementById(id) as HTMLStyleElement | null;
  if (text === null) {
    links.forEach((l) => { l.disabled = false; });
    style?.remove();
    return;
  }
  links.forEach((l) => { l.disabled = true; });
  if (!style) {
    style = doc.createElement('style');
    style.id = id;
    if (links.length) links[links.length - 1].after(style); else doc.head.append(style);
  }
  style.textContent = text;
}

/** Page URL to preview a stylesheet on: its own page, a page that lists it, else the home page. */
function previewPage(info: StylesheetInfo | undefined, urls: Map<string, string | null>) {
  for (const p of [info?.page, ...(info?.pages ?? [])]) {
    const url = p ? urls.get(p) : null;
    if (url !== null && url !== undefined) return url;
  }
  return '';
}

export function StylesheetsScreen(props: { path: string | null }) {
  const list = useLoad(() => api.stylesheets());
  const pages = useLoad(() => api.pages());
  const [creating, setCreating] = useState(false);
  if (!list.data) return <Loading error={list.error} />;

  const files = list.data.files;
  const remote = list.data.siteWide.filter((s) => /^(https?:)?\/\//.test(s));
  const urls = new Map((pages.data ?? []).map((p) => [p.path, p.url] as const));
  const selected = props.path ?? null;
  const open = (path: string) => navigate(`/styles?path=${encodeURIComponent(path)}`);
  const where = (f: StylesheetInfo) => [
    f.siteWide ? 'every page' : null,
    f.page ? `page ${f.page}` : null,
    f.pages.length ? `${f.pages.length} page(s) via extra_css` : null,
  ].filter(Boolean).join(' · ') || 'not loaded';

  return (
    <section class="styles-screen">
      <header class="screen-head">
        <h1>Stylesheets</h1>
        <div class="row"><button class="btn btn--primary" onClick={() => setCreating(true)}>+ New stylesheet</button></div>
      </header>
      <div class="styles-grid">
        <div class="card styles-list">
          <p class="muted small">Site-wide stylesheets load on every page, in the order listed in <code>extraCss</code>. A page's own stylesheet (<code>page.css</code> next to <code>page.md</code>) loads after them, only on that page. A file listed in a page's <code>extra_css</code> front matter loads on that page too.</p>
          {files.length === 0 && <p class="muted">No .css files in the docs folder yet.</p>}
          <ul class="plain">
            {files.map((f) => (
              <li key={f.path} class={f.path === selected ? 'on' : ''}>
                <a href={`#/styles?path=${encodeURIComponent(f.path)}`} class="mono">{f.path}</a>
                <span class="muted small"> {formatBytes(f.size)} · {where(f)}</span>
              </li>
            ))}
          </ul>
          {remote.length > 0 && <>
            <h3>Remote (extraCss)</h3>
            <ul class="plain">{remote.map((r) => <li key={r} class="mono small">{r}</li>)}</ul>
            <p class="muted small">Edit remote entries in Settings, in the config file.</p>
          </>}
        </div>
        {selected
          ? <StylesheetEditor key={selected} path={selected} info={files.find((f) => f.path === selected)} previewUrl={previewPage(files.find((f) => f.path === selected), urls)} onChanged={list.reload} />
          : <div class="card muted">Pick a stylesheet to edit it.</div>}
      </div>
      {creating && <NewStylesheetDialog onClose={() => setCreating(false)} onCreated={(p) => { setCreating(false); list.reload(); open(p); }} />}
    </section>
  );
}

function StylesheetEditor(props: { path: string; info: StylesheetInfo | undefined; previewUrl: string; onChanged: () => void }) {
  const { data, error, setData } = useLoad(() => api.stylesheet(props.path), [props.path]);
  const [text, setText] = useState('');
  const { busy, run } = useAction();
  const frame = useRef<HTMLIFrameElement>(null);
  useEffect(() => { if (data) setText(data.text); }, [data]);
  useEffect(() => applyCssPreview(frame.current, props.path, data && text !== data.text ? text : null), [text, data]);
  if (!data) return <Loading error={error} />;

  const dirty = text !== data.text;
  const done = (doc: StylesheetDocument | undefined) => { if (doc) { setData(doc); props.onChanged(); } };
  return (
    <div class="styles-editor">
      <div class="row styles-editor__head">
        <strong class="mono">{data.path}</strong>
        {data.page && <a class="small" href={`#/pages/edit?path=${encodeURIComponent(data.page)}`}>page: {data.page}</a>}
        <label class="check" title="List this file in extraCss so it loads on every page">
          <input type="checkbox" checked={data.siteWide} disabled={busy} onChange={async (e) => done(await run(() => api.setSiteWide(data.path, (e.target as HTMLInputElement).checked), 'Saved. The site is rebuilding.'))} /> Load on every page
        </label>
        <span class="spacer" />
        <button class="btn" disabled={!dirty} onClick={() => setText(data.text)}>Revert</button>
        <button class="btn btn--primary" disabled={busy || !dirty} onClick={async () => done(await run(() => api.saveStylesheet(data.path, data.hash, text), 'Saved'))}>Save</button>
        <button class="btn btn--danger" disabled={busy} onClick={async () => {
          const users = props.info?.pages.length ? ` ${props.info.pages.length} page(s) list it in extra_css; their front matter is not changed.` : '';
          if (!confirmAction(`Delete ${data.path}?${users}`)) return;
          if (await run(() => api.deleteStylesheet(data.path), 'Deleted')) { props.onChanged(); navigate('/styles'); }
        }}>Delete</button>
      </div>
      {props.info && props.info.pages.length > 0 && <p class="muted small">Listed in extra_css by: {props.info.pages.join(', ')}</p>}
      <div class="editor-grid editor-grid--styles">
        <div class="editor-code"><CodeEditor language="css" value={text} onChange={setText} onSave={() => { if (dirty) void run(() => api.saveStylesheet(data.path, data.hash, text), 'Saved').then(done); }} /></div>
        <div class="preview-pane">
          <iframe ref={frame} title="Preview" class="preview-frame" src={'/' + props.previewUrl + '?__cms=off'} onLoad={() => applyCssPreview(frame.current, props.path, dirty ? text : null)} />
        </div>
      </div>
      {!data.siteWide && !data.page && !(props.info?.pages.length) && (
        <p class="muted small">This file is not loaded anywhere yet. Turn on "Load on every page", or list it in a page's extra_css. The preview shows the home page.</p>
      )}
    </div>
  );
}

function NewStylesheetDialog(props: { onClose: () => void; onCreated: (path: string) => void }) {
  const [path, setPath] = useState('assets/css/site.css');
  const [siteWide, setSiteWide] = useState(true);
  const { busy, run } = useAction();
  const valid = /\.css$/i.test(path.trim());
  const create = async () => {
    const doc = await run(() => api.saveStylesheet(path.trim(), null, '', siteWide), 'Created');
    if (doc) props.onCreated(doc.path);
  };
  return (
    <Modal title="New stylesheet" onClose={props.onClose} actions={<>
      <button class="btn" onClick={props.onClose}>Cancel</button>
      <button class="btn btn--primary" disabled={busy || !valid} onClick={() => void create()}>Create</button>
    </>}>
      <Field label="Path in the docs folder" hint="For one page, use the page's path with .css, e.g. guide/setup.css for guide/setup.md. The page editor's Page CSS tab does this for you.">
        <input class="input mono" value={path} onInput={(e) => setPath((e.target as HTMLInputElement).value)} />
      </Field>
      <label class="check"><input type="checkbox" checked={siteWide} onChange={(e) => setSiteWide((e.target as HTMLInputElement).checked)} /> Load on every page (add to extraCss)</label>
    </Modal>
  );
}

