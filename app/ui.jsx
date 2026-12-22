import { motion, useReducedMotion } from 'motion/react';
import { ArrowDown, ArrowRight, Check, CircleNotch, ComputerTower, Cpu, Desktop, DownloadSimple,
  HardDrive, Lightning, Plus, ShieldCheck, X } from '@phosphor-icons/react';
import { backendName, bytes } from './native';
import brand from './brand.png';

export function Mark({ small = false }) {
  return <span className={small ? 'mark mark-small' : 'mark'} aria-hidden="true">
    <img src={brand} alt="" />
  </span>;
}

export function Transition({ children, className = '' }) {
  const reduced = useReducedMotion();
  return <motion.section className={className} initial={reduced ? false : { opacity: 0, y: 7 }}
    animate={{ opacity: 1, y: 0 }} transition={{ duration: 0.23, ease: 'easeOut' }}>{children}</motion.section>;
}

export function Tool({ icon: Icon, label, onClick, disabled, ...props }) {
  return <button className="tool" title={label} aria-label={label} type="button" onClick={onClick} disabled={disabled} {...props}>
    <Icon size={18} />
  </button>;
}

export function Spin({ size = 19 }) {
  return <CircleNotch className="spin" size={size} aria-hidden="true" />;
}

export function Heading({ title, text, actions }) {
  return <div className="heading"><div><h1>{title}</h1>{text && <p>{text}</p>}</div>{actions}</div>;
}

export function Empty({ icon: Icon, title, text }) {
  return <div className="empty"><span className="icon-box"><Icon size={23} /></span><h3>{title}</h3><p>{text}</p></div>;
}

export function HardwarePanel({ hardware, loading = false, refresh }) {
  if (!hardware) return <div className="device-report"><Spin /> {loading ? 'Checking this PC…' : 'Hardware report unavailable'}
    {refresh && <button className="soft" onClick={refresh}>Check again</button>}</div>;
  const devices = hardware.cuda.length ? hardware.cuda : hardware.vulkan;
  return <div className="device-report">
    <div className="device-title"><span className="icon-box"><Desktop size={21} /></span><div>
      <h3>This PC</h3><small>Detected locally</small></div></div>
    <dl className="device-lines">
      <div><dt><Cpu size={17} /> Processor</dt><dd>{hardware.cpu}</dd></div>
      <div><dt><ComputerTower size={17} /> Memory</dt><dd>{bytes(hardware.free)} free of {bytes(hardware.total)}</dd></div>
      <div><dt><Lightning size={17} /> Graphics</dt><dd>{devices.map(x => x.name).join(' + ') || hardware.adapters.join(' + ') || 'CPU inference'}</dd></div>
      <div><dt><HardDrive size={17} /> Storage</dt><dd>{bytes(hardware.diskFree)} free</dd></div>
    </dl>
  </div>;
}

export const fitLabels = { excellent: 'GPU fit', hybrid: 'CPU + GPU', cpu: 'CPU ready', tight: 'Close other apps', blocked: 'Too large for this PC' };

export function ModelRow({ entry, selected, onSelect, onInstall, onSource, status, recommended }) {
  const { model, fit } = entry;
  const statusText = status === 'paused' ? 'Paused' : status === 'verifying' ? 'Verifying' : 'In queue';
  const busy = ['queued', 'downloading', 'verifying', 'paused'].includes(status);
  return <div className={'model-row ' + (selected ? 'selected' : '')}>
    <span className={'model-glyph ' + (model.kind === 'community' ? 'orchid' : 'mint')}><Lightning weight="duotone" size={22} /></span>
    <div className="model-desc">
      <div className="name-line"><strong>{model.name}</strong>{recommended && <span className="recommended">Recommended</span>}</div>
      <div className="model-meta">{model.label} <i /> {bytes(model.bytes)} {fit && <><i /><span className={'fit ' + fit.tier} title={fit.reason}>{fitLabels[fit.tier]}</span></>}</div>
    </div>
    {onSource && <Tool label="Open model source" icon={ArrowRight} onClick={onSource} />}
    {model.installed ? <span className="installed"><Check size={17} /> Installed</span> :
      busy ? <span className="subtle">{statusText}</span> :
      onSelect ? <button type="button" className={'check-control ' + (selected ? 'on' : '')} aria-label={'Select ' + model.name}
        aria-pressed={Boolean(selected)} disabled={fit?.tier === 'blocked'} onClick={onSelect}>{selected && <Check size={15} weight="bold" />}</button> :
      <button type="button" className="soft" onClick={onInstall} disabled={fit?.tier === 'blocked'}><DownloadSimple size={16} /> Install</button>}
  </div>;
}

export function Onboarding({ hardware, catalog, selected, setSelected, busy, refresh, install, browse, skip, importFile, jobs }) {
  const selectedBytes = catalog.filter(x => selected.includes(x.model.id)).reduce((sum, x) => sum + x.model.bytes, 0);
  const pending = jobs.some(job => ['queued', 'downloading', 'verifying'].includes(job.status));
  const suggested = catalog.find(x => x.model.label === 'Everyday chat' && ['excellent', 'hybrid'].includes(x.fit.tier))
    || catalog.find(x => x.fit.tier !== 'blocked' && x.model.kind === 'standard');
  function toggle(id) {
    setSelected(selected.includes(id) ? selected.filter(item => item !== id) : [...selected, id]);
  }
  return <Transition className="setup page-scroll">
    <div className="setup-shell">
      <div className="setup-top"><span className="brand-inline"><Mark small /> HereSprint</span><button className="text-btn" onClick={skip}>Explore the app <ArrowRight size={15} /></button></div>
      <div className="setup-hero">
        <div className="setup-description"><span className="context-label"><ShieldCheck size={15} /> Local by design</span>
          <h1>AI runs here.</h1><p>Choose a model that fits this PC. HereSprint handles the download and setup.</p></div>
        <div className="hero-emblem" aria-hidden="true"><span /><span /><span /><Mark /></div>
      </div>
      <div className="setup-body">
        <div className="setup-models">
          <h2>Choose your models</h2><p className="subtle">Select one or more. You can always add another later.</p>
          <div className="set-model-list">{catalog.map(entry => <ModelRow key={entry.model.id} entry={entry}
            selected={selected.includes(entry.model.id)} status={jobs.find(job => job.id === entry.model.id)?.status}
            recommended={suggested?.model.id === entry.model.id} onSelect={() => toggle(entry.model.id)} />)}</div>
          {!catalog.length && <div className="blank-row"><Spin /> Matching models to your hardware…</div>}
          <div className="setup-links"><button className="text-btn" onClick={browse}>Search Hugging Face <ArrowRight size={15} /></button>
            <button className="text-btn" onClick={importFile}><Plus size={15} /> Import a GGUF</button></div>
        </div>
        <HardwarePanel hardware={hardware} loading={busy} refresh={refresh} />
      </div>
      <div className="setup-footer">
        <span className="subtle">{selected.length ? selected.length + ' selected · ' + bytes(selectedBytes) : 'Select a model to get started'}</span>
        <button className="primary" disabled={!selected.length && !pending} onClick={install}>
          {pending && !selected.length ? 'View downloads' : 'Install selected'} {pending && !selected.length ? <ArrowRight size={17} /> : <ArrowDown size={17} weight="bold" />}
        </button>
      </div>
    </div>
  </Transition>;
}

export function DownloadRow({ job, control }) {
  const percent = job.total ? Math.min(100, Math.round(job.received * 100 / job.total)) : 0;
  return <article className="download-row">
    <div className="download-head">
      <span className="icon-box"><DownloadSimple size={20} /></span>
      <div><strong>{job.model.name}</strong><small>{job.model.repository}</small></div>
      <span className={'status-label ' + job.status}>{job.status}</span>
    </div>
    <progress aria-label={job.model.name + ' download'} value={percent} max="100" />
    <div className="download-end">
      <span>{bytes(job.received)} / {bytes(job.total)} {job.speed > 0 && ' · ' + bytes(job.speed) + '/s'}</span>
      <div className="inline-actions">
        {['queued', 'downloading', 'verifying'].includes(job.status) && <button className="text-btn" onClick={() => control(job.id, 'pause')}>Pause</button>}
        {['paused', 'error', 'cancelled'].includes(job.status) && <button className="soft" onClick={() => control(job.id, 'resume')}>Resume</button>}
        {job.status !== 'installed' && job.status !== 'cancelled' && <Tool label="Cancel download" icon={X} onClick={() => control(job.id, 'cancel')} />}
      </div>
    </div>
    {job.error && <p className="field-error">{job.error}</p>}
  </article>;
}

export function ActiveLabel({ active, stage }) {
  if (stage) return <span className="runtime-label"><Spin size={15} /> {stage}</span>;
  return <span className="runtime-label"><span className={'status-dot ' + (active ? 'ready' : '')} />
    {active ? backendName(active.backend) + ' · ' + active.context.toLocaleString() + ' context' : 'Engine idle'}</span>;
}
