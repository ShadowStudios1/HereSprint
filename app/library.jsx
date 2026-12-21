import { useEffect, useState } from 'react';
import { ArrowLeft, ArrowRight, ArrowSquareOut, Check, Cpu, DownloadSimple, FolderOpen, Lightning, MagnifyingGlass,
  Repeat, Stack, Trash, WarningCircle } from '@phosphor-icons/react';
import { bytes, call } from './native';
import { Heading, ModelRow, Spin, Tool, Transition, fitLabels, Empty } from './ui';

const sorts = [['trending', 'Trending'], ['recent', 'Recently updated'], ['downloads', 'Most downloaded']];
const kinds = [['all', 'All models'], ['standard', 'Standard'], ['community', 'Uncensored']];
const date = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });
const count = new Intl.NumberFormat(undefined, { notation: 'compact', maximumFractionDigits: 1 });
const destination = (repo) => 'https://huggingface.co/' + repo.split('/').map(encodeURIComponent).join('/');
const looksLikeRepository = (query) => /^(?:https?:\/\/|huggingface\.co\/|[\w.-]+\/[\w.-]+$)/i.test(query);
const queueStates = ['queued', 'downloading', 'verifying', 'paused'];

function quantization(model) {
  const name = model.file.split('/').at(-1);
  return name.match(/(?:^|[._-])((?:(?:TQ|IQ|Q|MXFP)[1-8](?:_[A-Z0-9]+)*)|BF16|F16|F32)(?=\.gguf$)/i)?.[1].toUpperCase() || 'GGUF';
}

export function Models({ entries, models, jobs, loading, refresh, act, install, importFile, select, remove }) {
  const [tab, setTab] = useState('online');
  const status = id => jobs.find(job => job.id === id)?.status;
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Model library" text="Find and install models that run on this PC."
      actions={<button className="soft" onClick={importFile}><FolderOpen size={18} /> Import GGUF</button>} />
    <div className="tabs" role="group" aria-label="Model sources">
      {[['online', 'Hugging Face'], ['fit', 'Recommended for this PC'], ['local', 'Installed (' + models.length + ')']].map(([key, label]) =>
        <button key={key} className={tab === key ? 'active-tab' : ''} aria-pressed={tab === key} onClick={() => setTab(key)}>
          {label}
        </button>)}
    </div>
    {tab === 'online' && <Discovery act={act} install={install} select={select} models={models} status={status} />}
    {tab === 'fit' && <Recommended entries={entries} status={status} install={install} act={act} refresh={refresh} loading={loading} />}
    {tab === 'local' && (models.length ? <div className="model-list">{models.map(model =>
      <div className="model-row" key={model.id}><span className="model-glyph mint"><Lightning size={20} /></span>
        <div className="model-desc"><strong>{model.name}</strong>
          <div className="model-meta">{quantization(model)} <i /> {bytes(model.bytes)}</div></div>
        <button className="soft" onClick={() => select(model.id)}>Chat <ArrowRight size={15} /></button>
        <Tool icon={Trash} label={'Remove ' + model.name} onClick={() => remove(model)} /></div>)}</div> :
      <Empty icon={Stack} title="No models installed" text="Choose a GGUF file from Hugging Face or import a model you already have." />)}
  </div></Transition>;
}

function Recommended({ entries, status, install, act, refresh, loading }) {
  const [latest, setLatest] = useState({ loading: true, rows: [], error: '' });
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let active = true;
    setLatest(value => ({ ...value, loading: true, error: '' }));
    call('catalog.live').then(rows => {
      if (active) setLatest({ loading: false, rows, error: '' });
    }).catch(error => {
      if (active) setLatest({ loading: false, rows: [], error: error.message });
    });
    return () => { active = false; };
  }, [attempt]);
  const row = entry => <ModelRow key={entry.model.id} entry={entry} status={status(entry.model.id)}
    onInstall={() => install([entry.model.id])} onSource={() => act(() => call('open', { url: destination(entry.model.repository) }))} />;
  const ranked = [...entries].sort((a, b) => Number(a.fit.tier === 'blocked' || a.fit.tier === 'tight') -
    Number(b.fit.tier === 'blocked' || b.fit.tier === 'tight'));
  const fresh = latest.rows.filter(entry => !entries.some(known => known.model.id === entry.model.id));
  const freshStandard = fresh.filter(entry => entry.model.kind !== 'community');
  return <>
    <div className="section-label"><span><Cpu size={17} /> Matched to your hardware</span>
      <button className="text-btn" onClick={async () => { await refresh(); setAttempt(value => value + 1); }} disabled={loading || latest.loading}>
        <Repeat size={15} /> Refresh recommendations
      </button></div>
    <div className="model-list">{ranked.filter(entry => entry.model.kind !== 'community').map(row)}</div>
    <div className="section-label"><h2>Uncensored models</h2></div>
    <div className="model-list">{[...ranked.filter(entry => entry.model.kind === 'community'),
      ...fresh.filter(entry => entry.model.kind === 'community')].map(row)}</div>
    <div className="section-label"><h2>Recently updated standard models</h2></div>
    {latest.loading ? <div className="blank-row" role="status"><Spin /> Checking recent GGUF files for this PC…</div> :
      latest.error ? <p className="subtle" role="status">{latest.error} The catalog above is still available.</p> :
      !freshStandard.length ? <p className="subtle">No additional matching standard files were found in the latest results.</p> :
      <div className="model-list">{freshStandard.map(row)}</div>}
  </>;
}

function Discovery({ act, install, select, models, status }) {
  const [query, setQuery] = useState('');
  const [sort, setSort] = useState('trending');
  const [kind, setKind] = useState('all');
  const [limit, setLimit] = useState(36);
  const [reload, setReload] = useState(0);
  const [search, setSearch] = useState({ waiting: true, hits: [], error: null });
  const [repository, setRepository] = useState('');
  const direct = looksLikeRepository(query.trim());

  useEffect(() => {
    if (repository || direct) return undefined;
    let current = true;
    const timer = setTimeout(async () => {
      setSearch(s => ({ ...s, waiting: true, error: null }));
      try {
        const hits = await call('discover', { query, sort, kind, limit });
        if (current) setSearch({ waiting: false, hits, error: null });
      } catch (error) {
        if (current && !error.cancelled) setSearch({ waiting: false, hits: [], error: error.message });
      }
    }, query.trim() ? 430 : 0);
    return () => { current = false; clearTimeout(timer); };
  }, [query, sort, kind, limit, reload, repository, direct]);

  function changeQuery(next) {
    setQuery(next);
    setLimit(36);
    setSearch({ waiting: true, hits: [], error: null });
  }
  function changeFilter(set, next) {
    set(next);
    setLimit(36);
    setSearch({ waiting: true, hits: [], error: null });
  }

  if (repository) return <GgufFiles key={repository} repository={repository} act={act} install={install} select={select} models={models}
    status={status} close={() => setRepository('')} />;

  return <>
    <form className="catalog-search" onSubmit={event => {
      event.preventDefault();
      if (direct) setRepository(query.trim());
      else setReload(value => value + 1);
    }}>
      <div className="catalog-input"><MagnifyingGlass size={19} />
        <input type="search" aria-label="Search Hugging Face" placeholder="Search model names or paste a Hugging Face link"
          value={query} onChange={event => changeQuery(event.target.value)} maxLength={300} />
      </div>
      <button className={direct ? 'primary' : 'soft'} type="submit" aria-label={direct ? 'Open model repository' : 'Refresh online results'}>
        {direct ? 'Open repository' : <><Repeat size={16} /> Refresh</>}
      </button>
    </form>
    <div className="catalog-controls">
      <div className="pill-group" role="group" aria-label="Model type">
        {kinds.map(([value, label]) => <button key={value} aria-pressed={value === kind}
          onClick={() => changeFilter(setKind, value)}>{label}</button>)}
      </div>
      <select aria-label="Sort online models" value={sort} onChange={e => changeFilter(setSort, e.target.value)}>
        {sorts.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
    </div>
    {direct ? <Empty icon={Stack} title="Open this model"
      text="Open the repository to see its GGUF variants and download sizes." /> :
      <>
        <div className="section-label catalog-status"><span role="status">
          {search.waiting ? <><Spin size={16} /> Searching Hugging Face…</> :
            !search.error && <><span className="status-dot ready" /> {search.hits.length} live {search.hits.length === 1 ? 'result' : 'results'}</>}
        </span>
          {kind === 'community' && <small>Publisher-labeled uncensored or abliterated models</small>}
        </div>
        {search.error ? <div role="alert" className="catalog-error"><WarningCircle size={20} /><p>{search.error}</p>
          <button className="soft" onClick={() => setReload(value => value + 1)}>Retry</button></div> :
          !search.waiting && !search.hits.length ? <Empty icon={MagnifyingGlass} title="No matching GGUF repositories"
            text="Try a shorter name, a different model type, or a direct repository link." /> :
          <div className="model-list" aria-busy={search.waiting}>{search.hits.map(hit => {
            const [publisher, title] = hit.id.split('/');
            return <article className="model-row catalog-result" key={hit.id}>
              <span className={'model-glyph ' + (hit.community ? 'orchid' : 'mint')}><Stack size={20} /></span>
              <div className="model-desc">
                <div className="name-line"><strong>{title}</strong>
                  {hit.community && <span className="catalog-tag community">Uncensored</span>}
                  {hit.gated && <span className="catalog-tag">Access required</span>}
                </div>
                <div className="model-meta">{publisher} <i /> {count.format(hit.downloads)} downloads
                  {hit.updated && <><i /> Updated {date.format(new Date(hit.updated))}</>}</div>
              </div>
              {hit.gated ? <button className="soft" onClick={() => act(() => call('open', { url: destination(hit.id) }))}>
                Open source <ArrowSquareOut size={16} /></button> :
                <button className="soft" onClick={() => setRepository(hit.id)} aria-label={'Choose GGUF files for ' + title}>
                  Choose GGUF <ArrowRight size={15} /></button>}
            </article>;
          })}</div>}
        {!search.waiting && search.hits.length >= limit && limit < 96 && <div className="catalog-more">
          <button className="soft" onClick={() => setLimit(value => Math.min(96, value + 30))}>Show more models</button>
        </div>}
      </>}
  </>;
}

function GgufFiles({ repository, act, install, select, models, status, close }) {
  const [files, setFiles] = useState(null);
  const [error, setError] = useState('');
  const [filter, setFilter] = useState('all');
  const [fitOnly, setFitOnly] = useState(false);
  const [selected, setSelected] = useState([]);
  const [index, setIndex] = useState(0);
  useEffect(() => {
    let current = true;
    call('resolve', { repository }).then(result => {
      if (current) setFiles(result);
    }).catch(reason => {
      if (current) setError(reason.message);
    });
    return () => { current = false; };
  }, [repository, index]);

  const installedIds = new Set(models.map(model => model.id));
  const rows = files?.map(entry => ({ ...entry, quant: quantization(entry.model) })) ?? [];
  const quantizations = [...new Set(rows.map(row => row.quant))];
  const visible = rows.filter(row => (filter === 'all' || row.quant === filter) &&
    (!fitOnly || ['excellent', 'hybrid', 'cpu'].includes(row.fit.tier)));
  const download = rows.filter(({ model, fit }) => selected.includes(model.id) &&
    !installedIds.has(model.id) && !queueStates.includes(status(model.id)) && fit.tier !== 'blocked');
  const total = download.reduce((sum, row) => sum + row.model.bytes, 0);
  const first = rows[0]?.model;

  return <>
    <div className="section-label"><button className="text-btn" onClick={close}><ArrowLeft size={16} /> Back to catalog</button>
      {first && <button className="text-btn" onClick={() => act(() => call('open', { url: destination(first.repository) }))}>
        View Hugging Face source <ArrowSquareOut size={16} /></button>}
    </div>
    <section className="catalog-repo-heading"><span className={'model-glyph ' + (first?.kind === 'community' ? 'orchid' : 'mint')}><Stack size={22} /></span>
      <div><h2>{first?.name || 'GGUF files'}</h2><p>{first ? first.repository.split('/')[0] + ' · ' + first.license : repository}</p></div>
      {first?.kind === 'community' && <span className="catalog-tag community">Uncensored</span>}
    </section>
    {error ? <div role="alert" className="catalog-error"><WarningCircle size={20} /> <p>{error}</p>
      <button className="soft" onClick={() => { setError(''); setIndex(value => value + 1); }}>Retry</button></div> :
      !files ? <div className="blank-row" role="status"><Spin /> Loading the repository's verified GGUF files…</div> :
      <>
        <div className="catalog-controls">
          <label className="control-label">Quantization
            <select value={filter} onChange={event => setFilter(event.target.value)}>
              <option value="all">All variants</option>{quantizations.map(option => <option key={option}>{option}</option>)}
            </select>
          </label>
          <label className="control-label"><input type="checkbox" checked={fitOnly} onChange={event => setFitOnly(event.target.checked)} />
            Fits this PC</label>
        </div>
        {visible.length === 0 ? <Empty icon={Cpu} title="No variants match these filters"
          text="Show all variants to compare memory use and download sizes." /> :
          <div className="model-list">{visible.map(({ model, fit, quant }) => {
            const installed = installedIds.has(model.id);
            const queued = queueStates.includes(status(model.id));
            const recommended = quant === 'Q4_K_M' && ['hybrid', 'excellent', 'cpu'].includes(fit.tier);
            return <div className={'model-row gguf-row ' + (selected.includes(model.id) ? 'selected' : '')} key={model.id}>
              <span className="quant-chip">{quant}</span>
              <div className="model-desc"><div className="name-line"><strong>{model.file.split('/').at(-1)}</strong>
                {recommended && <span className="recommended">Balanced choice</span>}</div>
                <div className="model-meta">{bytes(model.bytes)} <i /><span className={'fit ' + fit.tier} title={fit.reason}>{fitLabels[fit.tier]}</span></div>
              </div>
              {installed ? <button className="soft" onClick={() => select(model.id)}><Check size={16} /> Chat</button> :
                queued ? <span className="subtle">In downloads</span> :
                <label className="gguf-checkbox" title={fit.reason}>
                  <input type="checkbox" aria-label={'Select ' + model.file} disabled={fit.tier === 'blocked'} checked={selected.includes(model.id)}
                    onChange={event => setSelected(items => event.target.checked ? [...items, model.id] : items.filter(id => id !== model.id))} />
                </label>}
            </div>;
          })}</div>}
        <div className="gguf-footer">
          <span className="subtle">{download.length ? download.length + ' selected · ' + bytes(total) : 'Select one or more GGUF files'}</span>
          <button className="primary" disabled={!download.length} onClick={() => install(download.map(row => row.model.id))}>
            <DownloadSimple size={17} /> Install selected
          </button>
        </div>
      </>}
  </>;
}
