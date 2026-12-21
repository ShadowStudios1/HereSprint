import { createRoot } from 'react-dom/client';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AnimatePresence, MotionConfig, motion } from 'motion/react';
import { ArrowDown, ArrowRight, ArrowUp, ChatCircleDots, Copy, Cpu,
  DownloadSimple, Export, FolderOpen, Gauge, GitBranch, HardDrive, Lightning, List,
  Note, PencilSimple, Plus, Repeat, SealCheck, SlidersHorizontal, Sparkle, Square, Stack,
  Trash, WarningCircle, X } from '@phosphor-icons/react';
import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { backendName, bytes, call, subscribe } from './native';
import { ActiveLabel, DownloadRow, HardwarePanel, Heading, Mark, ModelRow, Onboarding, Spin, Tool, Transition } from './ui';
import './style.css';

const pages = [
  ['chat', 'Chat', ChatCircleDots], ['models', 'Model library', Stack],
  ['downloads', 'Downloads', DownloadSimple], ['performance', 'Performance', Gauge],
  ['memory', 'Memory', Note], ['assistants', 'Assistants', Sparkle], ['settings', 'Settings', SlidersHorizontal],
];
const starters = [
  ['Explain a topic', 'Explain a topic I’m curious about in plain language. Ask me which one.'],
  ['Write something', 'Help me write a clear, friendly email. Ask me who it’s for and what I want to say.'],
  ['Work through code', 'Help me understand a piece of code. Ask me to paste it and tell you what I’m trying to do.'],
];
const blank = { chats: [], models: [], jobs: [], memories: [], presets: [], active: null, last: null };

function App() {
  const [state, setState] = useState(blank);
  const [prefs, setPrefs] = useState(null);
  const [page, setPage] = useState('chat');
  const [setup, setSetup] = useState(false);
  const [booted, setBooted] = useState(false);
  const [hardware, setHardware] = useState(null);
  const [catalog, setCatalog] = useState([]);
  const [checking, setChecking] = useState(false);
  const [chosen, setChosen] = useState([]);
  const [modelId, setModelId] = useState('');
  const [chatId, setChatId] = useState('');
  const [messages, setMessages] = useState([]);
  const [draft, setDraft] = useState('');
  const [pending, setPending] = useState(null);
  const [stage, setStage] = useState('');
  const [notice, setNotice] = useState(null);
  const [sidebar, setSidebar] = useState(true);
  const [dialog, setDialog] = useState(null);
  const [working, setWorking] = useState(false);
  const autoStart = useRef(false);
  const current = useRef('');
  const composer = useRef(null);
  const noticeId = useRef(0);
  const visible = useRef(null);

  function notify(text, error = false) { setNotice({ text, error, id: ++noticeId.current }); }
  const act = useCallback(async (work) => {
    try { return await work(); }
    catch (error) { if (!error.cancelled) notify(error.message, true); return undefined; }
  }, []);

  async function refreshState() {
    const next = await call('snapshot');
    setState(previous => ({ ...previous, ...next }));
    return next;
  }

  const refreshHardware = useCallback(async () => {
    setChecking(true);
    try {
      const machine = await call('hardware');
      const entries = await call('catalog');
      setHardware(machine);
      setCatalog(entries);
      setChosen(old => {
        if (old.length > 0) return old;
        const preferred = entries.find(x => x.model.label === 'Everyday chat' && ['excellent', 'hybrid'].includes(x.fit.tier))
          || entries.find(x => x.model.kind === 'standard' && x.fit.tier !== 'blocked');
        return preferred ? [preferred.model.id] : [];
      });
    } catch (e) { notify(e.message, true); }
    finally { setChecking(false); }
  }, []);

  useEffect(() => {
    let live = true;
    call('bootstrap').then(boot => {
      if (!live) return;
      setState(s => ({ ...s, ...boot }));
      setPrefs(boot.prefs);
      setSetup(!boot.onboarded && !boot.models.some(model => model.installed));
      setModelId(boot.chats[0]?.model || boot.models.find(model => model.installed)?.id || '');
      if (boot.chats[0]) setChatId(boot.chats[0].id);
      setBooted(true);
      refreshHardware();
    }).catch(e => notify(e.message, true));
    return () => { live = false; };
  }, [refreshHardware]);

  useEffect(() => subscribe((event, data) => {
    if (event === 'stage') setStage(data.text);
    if (event === 'active') {
      setState(s => ({ ...s, active: data.id ? data : null }));
      setStage('');
    }
    if (event === 'download') {
      setState(s => ({ ...s, jobs: [data, ...s.jobs.filter(job => job.id !== data.id)] }));
    }
    if (event === 'installed') {
      setState(s => ({ ...s, models: [data, ...s.models.filter(model => model.id !== data.id)] }));
      setCatalog(s => s.map(entry => entry.model.id === data.id ? { ...entry, model: data } : entry));
      setModelId(id => id || data.id);
      notify(data.name + ' installed.');
      if (autoStart.current) {
        autoStart.current = false;
        setWorking(true);
        act(async () => {
          try {
            await call('model.load', { id: data.id });
            await call('setup.done');
            setModelId(data.id);
            setSetup(false);
            setPage('chat');
          } finally { setStage(''); setWorking(false); }
        });
      }
    }
    if (event === 'delta') {
      setPending(previous => previous?.id === data.id ? { ...previous, reply: previous.reply + data.text } : previous);
    }
  }), [act]);

  useEffect(() => {
    current.current = chatId;
    setMessages([]);
    if (chatId) call('chat.messages', { id: chatId }).then(list => {
      if (current.current === chatId) setMessages(list);
    }).catch(e => notify(e.message, true));
  }, [chatId]);

  useEffect(() => {
    if (!notice) return;
    const timer = setTimeout(() => setNotice(null), notice.error ? 10000 : 4200);
    return () => clearTimeout(timer);
  }, [notice]);

  useEffect(() => {
    const box = visible.current;
    if (!box) return;
    if (pending || box.scrollHeight - box.scrollTop - box.clientHeight < 180) box.scrollTop = box.scrollHeight;
  }, [messages, pending]);

  useEffect(() => {
    document.documentElement.dataset.theme = prefs?.theme || 'dark';
    document.documentElement.dataset.motion = prefs?.reducedMotion ? 'reduce' : 'system';
  }, [prefs]);

  const installed = state.models.filter(model => model.installed);
  const model = installed.find(item => item.id === modelId) || installed[0];
  const active = state.active;
  const rootChat = state.chats.find(chat => chat.id === chatId);
  const usableJobs = state.jobs.filter(job => ['queued', 'downloading', 'verifying', 'paused', 'error'].includes(job.status));
  const navigate = (target) => { setPage(target); setSetup(false); };

  async function newChat(preset) {
    const created = await call('chat.create', { preset });
    setState(s => ({ ...s, chats: [created, ...s.chats] }));
    setChatId(created.id);
    setDraft('');
    navigate('chat');
    return created;
  }

  async function selectChat(chat) {
    setChatId(chat.id);
    if (chat.model) setModelId(chat.model);
    setDraft('');
    navigate('chat');
  }

  useEffect(() => {
    const handler = (event) => {
      if (event.ctrlKey && event.key.toLowerCase() === 'n' && !pending && booted) {
        event.preventDefault();
        act(() => newChat());
      }
      if (event.key === 'Escape') setDialog(null);
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  }, [booted, pending, act]);

  async function send(event) {
    event?.preventDefault();
    const text = draft.trim();
    if (!text || !model || pending) return;
    setDraft('');
    await act(async () => {
      const id = chatId || (await newChat()).id;
      setPending({ id, text, reply: '' });
      try {
        const result = await call('chat.send', { id, model: model.id, text });
        if (current.current === id) setMessages(await call('chat.messages', { id }));
        await refreshState();
        setState(s => ({ ...s, last: result }));
      } catch (error) {
        if (current.current === id) setDraft(text);
        throw error;
      } finally {
        setPending(null);
        setStage('');
      }
    });
  }

  async function queue(ids, first = false) {
    if (!ids.length) { navigate('downloads'); return; }
    if (first || !installed.length) autoStart.current = true;
    if (first) await call('setup.done');
    for (const id of ids) {
      const job = await call('download', { id });
      setState(s => ({ ...s, jobs: [job, ...s.jobs.filter(item => item.id !== id)] }));
    }
    navigate('downloads');
    setChosen([]);
  }

  const importFile = () => act(async () => {
    if (!installed.length) autoStart.current = true;
    const imported = await call('import');
    if (!imported?.length && !installed.length) autoStart.current = false;
    if (imported?.length) await refreshState();
  });

  const reportOptions = useMemo(() => ({
    active, hardware, checking, refreshHardware, last: state.last,
  }), [active, hardware, checking, refreshHardware, state.last]);

  function confirm(title, text, run, label = 'Remove') { setDialog({ title, text, run, label }); }
  function rename() {
    if (!rootChat) return;
    setDialog({
      title: 'Rename chat', label: 'Save name', initial: rootChat.title,
      run: async (title) => { await call('chat.rename', { id: chatId, title }); await refreshState(); },
    });
  }
  function removeChat() {
    if (!rootChat) return;
    confirm('Delete this conversation?', 'This removes its messages from this PC.', async () => {
      await call('chat.delete', { id: chatId });
      setChatId('');
      await refreshState();
    }, 'Delete chat');
  }

  async function branch(turn) {
    const copy = await call('chat.branch', { id: chatId, until: turn.id });
    await refreshState();
    await selectChat(copy);
  }

  async function applyPrefs(next) {
    const value = await call('settings', next);
    setPrefs(value);
    notify('Settings saved.');
  }

  return <MotionConfig reducedMotion={prefs?.reducedMotion ? 'always' : 'user'}>
    {!booted ? <div className="boot"><Mark /><h1>HereSprint</h1><Spin /></div> :
      setup ? <Onboarding hardware={hardware} catalog={catalog} busy={checking} selected={chosen}
        setSelected={setChosen} jobs={state.jobs} refresh={refreshHardware} install={() => act(() => queue(chosen, true))}
        browse={() => navigate('models')} skip={() => act(async () => { await call('setup.done'); navigate('chat'); })} importFile={importFile} /> :
      <div className={'shell ' + (sidebar ? '' : 'collapsed')}>
        <aside className="sidebar" aria-label="Main navigation">
          <div className="brand"><Mark small /><span>HereSprint</span></div>
          <button className="new-chat" onClick={() => act(() => newChat())}><Plus size={18} weight="bold" /> New chat <kbd>Ctrl N</kbd></button>
          <nav>{pages.map(([key, label, Icon]) => <button key={key} className={'nav-row ' + (page === key ? 'current' : '')}
            aria-current={page === key ? 'page' : undefined} onClick={() => navigate(key)}><Icon size={20} />
            <span>{label}</span>{key === 'downloads' && usableJobs.length > 0 && <span className="nav-count">{usableJobs.length}</span>}</button>)}</nav>
          <div className="recent"><h2>Recent chats</h2>
            {state.chats.length === 0 && <p>Your conversations appear here.</p>}
            {state.chats.map(chat => <button key={chat.id} className={page === 'chat' && chat.id === chatId ? 'chosen-chat' : ''}
              title={chat.title} onClick={() => selectChat(chat)}><ChatCircleDots size={15} /><span>{chat.title}</span></button>)}
          </div>
          <div className="offline"><span className="status-dot ready" /> Runs on this PC</div>
        </aside>
        <main className="workspace">
          <header className="topbar"><div className="topbar-start">
            <Tool label={sidebar ? 'Hide sidebar' : 'Show sidebar'} icon={List} onClick={() => setSidebar(s => !s)} />
            <span>{pages.find(item => item[0] === page)?.[1]}</span></div>
            <div className="topbar-end"><ActiveLabel active={active} stage={stage} />
              {page === 'chat' && rootChat && <div className="topbar-tools">
                <Tool icon={PencilSimple} label="Rename chat" onClick={rename} disabled={Boolean(pending)} />
                <Tool icon={Export} label="Export chat" onClick={() => act(() => call('export', { id: chatId }))} />
                <Tool icon={Trash} label="Delete chat" onClick={removeChat} disabled={Boolean(pending)} />
              </div>}
            </div>
          </header>
          {page === 'chat' && <section className="chat-surface" aria-label="Conversation">
            <div className="chat-scroll" ref={visible}>
              {messages.length === 0 && pending?.id !== chatId ? <Transition className="chat-hero">
                <div className="chat-identity"><Mark /><span className="orbit" aria-hidden="true" /></div>
                <h1>What would you like to do?</h1><p>{model ? 'Ask a question, get unstuck, or work through an idea.' : 'Pick a model to start chatting on this PC.'}</p>
                {model ? <div className="starter-row">{starters.map(([title, text]) =>
                  <button key={title} className="soft" onClick={() => { setDraft(text); composer.current?.focus(); }}>{title} <ArrowRight size={15} /></button>)}</div> :
                  <div className="starter-row"><button className="primary" onClick={() => navigate('models')}>Find a model <ArrowRight size={17} /></button>
                    <button className="soft" onClick={importFile}><FolderOpen size={16} /> Import GGUF</button></div>}
              </Transition> : <div className="conversation">
                {messages.map(turn => <Bubble key={turn.id} turn={turn} branch={() => act(() => branch(turn))} notify={notify} />)}
                {pending?.id === chatId && <><Bubble turn={{ role: 'user', text: pending.text }} notify={notify} />
                  <Bubble turn={{ role: 'assistant', text: pending.reply }} waiting={!pending.reply} streaming notify={notify} /></>}
              </div>}
            </div>
            <div className="composer-wrap">
              <form className="composer" onSubmit={send}>
                <textarea ref={composer} aria-label="Message" placeholder={model ? 'Message HereSprint' : 'Install a model to start chatting'}
                  value={draft} onChange={event => setDraft(event.target.value)} disabled={!model || working}
                  maxLength={24000} onKeyDown={event => {
                    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
                      event.preventDefault();
                      send();
                    }
                  }} />
                <div className="composer-controls">
                  <select aria-label="Model for chat" disabled={!installed.length || !!pending || working} value={model?.id || ''}
                    onChange={event => setModelId(event.target.value)}>
                    {!installed.length && <option value="">No model selected</option>}
                    {installed.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
                  </select>
                  {pending ? <button type="button" className="send stop" aria-label="Stop generation" onClick={() => act(() => call('chat.stop'))}>
                    <Square weight="fill" size={15} /></button> : <button className="send" type="submit" aria-label="Send message"
                      disabled={!draft.trim() || !model || working}><ArrowUp weight="bold" size={20} /></button>}
                </div>
              </form>
              <span className="composer-note">{state.last?.tokensPerSecond > 0 && !pending
                ? state.last.tokensPerSecond.toFixed(1) + ' tokens/s in the last reply' : 'Your chats stay on this PC.'}</span>
            </div>
          </section>}
          {page === 'models' && <Models entries={catalog} models={installed} jobs={state.jobs} loading={checking} refresh={refreshHardware}
            act={act} install={id => act(() => queue([id]))} importFile={importFile}
            select={id => { setModelId(id); navigate('chat'); }}
            remove={item => confirm('Remove this model?', item.repository ? 'The installed model file will be deleted from this PC.' :
              'The model will be removed from HereSprint. The original GGUF file stays where it is.',
              async () => { await call('model.remove', { id: item.id }); await refreshState(); await refreshHardware(); })} />}
          {page === 'downloads' && <Transition className="page-scroll"><div className="content">
            <Heading title="Downloads" text="Models are verified before they appear in your library."
              actions={<button className="soft" onClick={() => navigate('models')}>Find models <ArrowRight size={16} /></button>} />
            {working && <div className="inline-status"><Spin /> {stage || 'Testing your first model…'}</div>}
            {!state.jobs.length && <Empty icon={DownloadSimple} title="No downloads yet" text="Pick a model to install it here." />}
            <div className="download-list">{[...state.jobs].sort((a, b) => Number(a.status === 'installed') - Number(b.status === 'installed'))
              .map(job => <DownloadRow job={job} key={job.id} control={(id, action) => act(async () => {
                await call('download.control', { id, action });
                await refreshState();
              })} />)}</div>
          </div></Transition>}
          {page === 'performance' && <Performance {...reportOptions} model={model} working={working || !!pending}
            act={act} start={() => setWorking(true)} end={() => { setWorking(false); setStage(''); }} />}
          {page === 'memory' && <Memory notes={state.memories} enabled={prefs.useMemory}
            act={act} update={notes => setState(s => ({ ...s, memories: notes }))} confirm={confirm} />}
          {page === 'assistants' && <Assistants presets={state.presets} act={act} open={preset => newChat(preset)}
            update={presets => setState(s => ({ ...s, presets }))} confirm={confirm} />}
          {page === 'settings' && <Settings key={JSON.stringify(prefs)} prefs={prefs} hardware={hardware}
            save={next => act(() => applyPrefs(next))} act={act}
            installCuda={() => act(async () => {
              await call('cuda.install');
              await refreshHardware();
              notify('CUDA acceleration is ready.');
            })} />}
        </main>
      </div>}
    <AnimatePresence>{notice && <motion.div key={notice.id} role={notice.error ? 'alert' : 'status'}
      className={'toast ' + (notice.error ? 'negative' : '')} initial={{ opacity: 0, y: 9 }} animate={{ opacity: 1, y: 0 }}
      exit={{ opacity: 0, y: 5 }} transition={{ duration: 0.18 }}>
      {notice.error ? <WarningCircle size={20} /> : <SealCheck size={20} />}<span>{notice.text}</span>
      <Tool label="Dismiss notification" icon={X} onClick={() => setNotice(null)} />
    </motion.div>}</AnimatePresence>
    {dialog && <Confirmation dialog={dialog} close={() => setDialog(null)} act={act} />}
  </MotionConfig>;
}

function Bubble({ turn, branch, notify, waiting, streaming }) {
  const fromUser = turn.role === 'user';
  return <article className={'bubble ' + (fromUser ? 'user' : 'assistant')}>
    {!fromUser && <span className="avatar"><Lightning size={17} weight="fill" /></span>}
    <div className="bubble-body">
      {!fromUser && <span className="speaker">HereSprint</span>}
      {waiting ? <div className="thinking"><span /><span /><span /><span className="sr-only">Preparing response</span></div> :
        fromUser ? <div className="plain-message">{turn.text}</div> :
        streaming ? <div className="plain-message stream-text">{turn.text}<span className="cursor" /></div> :
        <Markdown skipHtml remarkPlugins={[remarkGfm]} components={{
          a: ({ children }) => <span className="inactive-link">{children}</span>,
          img: ({ alt }) => <span>[{alt || 'Image'}]</span>,
        }}>{turn.text}</Markdown>}
      {!waiting && !streaming && <div className="bubble-tools">
        <Tool icon={Copy} label="Copy message" onClick={async () => {
          try { await navigator.clipboard.writeText(turn.text); notify('Message copied.'); }
          catch { notify('Select the text to copy the message.', true); }
        }} />
        {branch && <Tool icon={GitBranch} label="Branch at this message" onClick={branch} />}
      </div>}
    </div>
  </article>;
}

function Empty({ icon: Icon, title, text }) {
  return <div className="empty"><span className="icon-box"><Icon size={23} /></span><h3>{title}</h3><p>{text}</p></div>;
}

function Models({ entries, models, jobs, loading, refresh, act, install, importFile, select, remove }) {
  const [tab, setTab] = useState('fit');
  const [query, setQuery] = useState('');
  const [sort, setSort] = useState('recent');
  const [waiting, setWaiting] = useState(false);
  const [found, setFound] = useState(null);
  const [files, setFiles] = useState(null);
  const [repository, setRepository] = useState('');
  const repoLink = repo => call('open', { url: 'https://huggingface.co/' + repo });
  const status = id => jobs.find(job => job.id === id)?.status;
  const row = entry => <ModelRow key={entry.model.id} entry={entry} status={status(entry.model.id)} onInstall={() => install(entry.model.id)}
    onSource={entry.model.repository ? () => act(() => repoLink(entry.model.repository)) : undefined} />;

  function run(task) {
    return act(async () => {
      setWaiting(true);
      try { return await task(); }
      finally { setWaiting(false); }
    });
  }
  const resolve = (id) => run(async () => { setFiles(await call('resolve', { repository: id })); setRepository(id); });
  const search = (event) => {
    event.preventDefault();
    if (query.startsWith('https://') || (query.includes('/') && !query.includes(' '))) return resolve(query);
    return run(async () => { setFiles(null); setFound(await call('discover', { query, sort })); });
  };
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Model library" text="Choose what to run on this PC."
      actions={<button className="soft" onClick={importFile}><FolderOpen size={18} /> Import GGUF</button>} />
    <div className="tabs" role="group" aria-label="Model sources">
      {[['fit', 'Recommended'], ['local', 'Installed (' + models.length + ')'], ['online', 'Discover online']].map(([key, label]) =>
        <button key={key} className={tab === key ? 'active-tab' : ''} aria-pressed={tab === key} onClick={() => setTab(key)}>{label}</button>)}
    </div>
    {tab === 'fit' && <>
      <div className="section-label"><span><Cpu size={17} /> Matched to your hardware</span>
        <button className="text-btn" onClick={refresh} disabled={loading}><Repeat size={15} /> {loading ? 'Checking…' : 'Check again'}</button></div>
      <div className="model-list">{entries.map(row)}</div>
      {!entries.length && <div className="blank-row"><Spin /> Checking this PC…</div>}
    </>}
    {tab === 'local' && (models.length ? <div className="model-list">{models.map(model =>
      <div className="model-row" key={model.id}><span className="model-glyph mint"><Lightning size={20} /></span>
        <div className="model-desc"><strong>{model.name}</strong><div className="model-meta">{bytes(model.bytes)} <i /> {model.label}</div></div>
        <button className="soft" onClick={() => select(model.id)}>Chat <ArrowRight size={15} /></button>
        <Tool icon={Trash} label={'Remove ' + model.name} onClick={() => remove(model)} /></div>)}</div> :
      <Empty icon={Stack} title="No models installed" text="Download a recommended model or import a GGUF file." />)}
    {tab === 'online' && <>
      <form className="search-row" onSubmit={search}>
        <input aria-label="Search Hugging Face" placeholder="Search Hugging Face or paste a model link" value={query} onChange={e => setQuery(e.target.value)} />
        <select aria-label="Sort models" value={sort} onChange={e => setSort(e.target.value)}>
          <option value="recent">Recently updated</option><option value="trending">Trending</option><option value="downloads">Most downloaded</option>
        </select>
        <button className="primary" disabled={waiting}>{waiting ? <Spin /> : 'Search'}</button>
      </form>
      {files ? <><div className="section-label"><button className="text-btn" onClick={() => setFiles(null)}>← Back to search</button>
        <button className="text-btn" onClick={() => act(() => repoLink(repository.replace('https://huggingface.co/', '')))}>Repository <ArrowRight size={15} /></button></div>
        <div className="model-list">{files.map(row)}</div></> :
        found?.length ? <div className="model-list">{found.map(item => <div key={item.id} className="model-row">
          <span className="model-glyph mint"><Stack size={21} /></span><div className="model-desc"><strong>{item.id.split('/')[1]}</strong>
            <div className="model-meta">{item.id.split('/')[0]} <i /> {item.downloads.toLocaleString()} downloads
              {item.community && <><i /> Community</>}</div></div>
          <button className="soft" disabled={waiting} onClick={() => resolve(item.id)}>View files <ArrowRight size={15} /></button>
        </div>)}</div> : <Empty icon={Stack} title={found ? 'No matching models' : 'Discover GGUF models'}
          text={found ? 'Try another name or paste a Hugging Face model link.' : 'Searching connects to Hugging Face. Your chats stay on this PC.'} />}
    </>}
  </div></Transition>;
}

function Performance({ active, hardware, checking, refreshHardware, last, model, working, start, end, act }) {
  const [samples, setSamples] = useState([]);
  async function benchmark() {
    start();
    await act(async () => {
      try { setSamples(await call('benchmark', { id: model.id })); }
      finally { end(); }
    });
  }
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Performance" text="See how your models run on this PC."
      actions={<button className="soft" disabled={checking || working} onClick={refreshHardware}><Repeat size={16} /> Refresh hardware</button>} />
    <div className="performance-grid">
      <HardwarePanel hardware={hardware} loading={checking} refresh={refreshHardware} />
      <section className="panel"><h2>Inference engine</h2>
        <dl className="stat-lines"><div><dt>Model</dt><dd>{active?.name || 'Idle'}</dd></div>
          <div><dt>Backend</dt><dd>{active ? backendName(active.backend) + ' · ' + active.device : '—'}</dd></div>
          {active?.modelLayers != null && <div><dt>Layers offloaded</dt><dd>{active.gpuLayers} / {active.modelLayers}</dd></div>}
          <div><dt>Load time</dt><dd>{active ? active.loadSeconds.toFixed(1) + ' s' : '—'}</dd></div>
          <div><dt>Last reply speed</dt><dd>{last?.tokensPerSecond ? last.tokensPerSecond.toFixed(1) + ' tokens/s' : '—'}</dd></div>
          <div><dt>First token</dt><dd>{last?.firstTokenSeconds ? last.firstTokenSeconds.toFixed(2) + ' s' : '—'}</dd></div>
        </dl>
        <button className="soft" disabled={!active || working} onClick={() => act(() => call('model.unload'))}>Unload model</button>
      </section>
    </div>
    <section className="panel benchmark"><div className="section-label"><h2>Compare backends</h2><button className="primary" disabled={!model || working}
      onClick={benchmark}>{working ? <Spin /> : <Gauge size={17} />} Run benchmark</button></div>
      <p className="subtle">Runs the same short prompt on each compatible backend using the selected model.</p>
      {samples.length > 0 && <table><thead><tr><th>Backend</th><th>Generation</th><th>Prompt</th><th>First token</th></tr></thead>
        <tbody>{samples.map(sample => <tr key={sample.backend}><th>{backendName(sample.backend)}</th>
          {sample.error ? <td colSpan="3">{sample.error}</td> : <><td>{sample.tokensPerSecond.toFixed(1)} tok/s</td>
            <td>{sample.promptPerSecond.toFixed(1)} tok/s</td><td>{sample.firstTokenSeconds.toFixed(2)} s</td></>}</tr>)}</tbody></table>}
    </section>
  </div></Transition>;
}

function Memory({ notes, enabled, act, update, confirm }) {
  const [value, setValue] = useState('');
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Memory" text={enabled ? 'Save details you want the assistant to remember in future chats.' : 'Saved notes are currently disabled in chat settings.'} />
    <form className="panel form-stack" onSubmit={event => { event.preventDefault(); act(async () => {
      update(await call('memory.add', { text: value }));
      setValue('');
    }); }}>
      <label htmlFor="memory-note">New memory</label><textarea id="memory-note" placeholder="For example, I prefer short answers with examples."
        value={value} onChange={e => setValue(e.target.value)} maxLength={1600} />
      <button className="primary" disabled={!value.trim()}><Plus size={17} /> Save memory</button>
    </form>
    {notes.length > 0 && <div className="notes">{notes.map(note => <div className="note-row" key={note.id}><p>{note.text}</p>
      <Tool icon={Trash} label="Delete memory" onClick={() => confirm('Delete this memory?', 'It will be removed from this PC.',
        async () => update(await call('memory.remove', { id: note.id })), 'Delete memory')} /></div>)}</div>}
  </div></Transition>;
}

function Assistants({ presets, act, open, update, confirm }) {
  const [edit, setEdit] = useState(null);
  const field = (name, value) => setEdit(s => ({ ...s, [name]: value }));
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Assistants" text="Save instructions for a task, writing style, or character."
      actions={<button className="soft" onClick={() => setEdit({ id: '', name: '', prompt: '', kind: 'assistant' })}><Plus size={18} /> New assistant</button>} />
    {edit && <form className="panel form-stack" onSubmit={event => { event.preventDefault(); act(async () => {
      update(await call('preset.save', edit)); setEdit(null);
    }); }}>
      <label htmlFor="assistant-name">Name</label><input id="assistant-name" value={edit.name} onChange={e => field('name', e.target.value)} maxLength={70} required />
      <label htmlFor="assistant-instructions">Instructions</label><textarea id="assistant-instructions" value={edit.prompt}
        onChange={e => field('prompt', e.target.value)} maxLength={5000} required />
      <div className="inline-actions"><button className="primary">Save assistant</button>
        <button className="text-btn" type="button" onClick={() => setEdit(null)}>Cancel</button></div>
    </form>}
    {!presets.length && !edit && <Empty icon={Sparkle} title="No saved assistants" text="Create an assistant to reuse its instructions across chats." />}
    <div className="model-list">{presets.map(preset => <div className="model-row" key={preset.id}>
      <span className="model-glyph mint"><Sparkle size={21} /></span><div className="model-desc"><strong>{preset.name}</strong>
        <div className="model-meta clipped">{preset.prompt}</div></div>
      <button className="soft" onClick={() => act(() => open(preset.id))}>Start chat <ArrowRight size={15} /></button>
      <Tool icon={PencilSimple} label={'Edit ' + preset.name} onClick={() => setEdit(preset)} />
      <Tool icon={Trash} label={'Delete ' + preset.name} onClick={() => confirm('Delete this assistant?', 'Existing conversations remain on this PC.',
        async () => update(await call('preset.delete', { id: preset.id })), 'Delete assistant')} />
    </div>)}</div>
  </div></Transition>;
}

function Settings({ prefs, hardware, save, act, installCuda }) {
  const [state, setState] = useState(prefs);
  const [installing, setInstalling] = useState(false);
  const set = (name, value) => setState(previous => ({ ...previous, [name]: value }));
  const devices = state.backend === 'cuda' ? hardware?.cuda || [] : hardware?.vulkan || [];
  const chosen = state.devices.split(',').filter(Boolean);
  return <Transition className="page-scroll"><div className="content">
    <Heading title="Settings" text="Adjust how HereSprint looks and runs." actions={<button className="primary" onClick={() => save(state)}>Save settings</button>} />
    <section className="panel settings"><h2>Appearance</h2>
      <label>Theme <select value={state.theme} onChange={e => set('theme', e.target.value)}>
        <option value="dark">Dark</option><option value="light">Light</option></select></label>
      <label>Reduce motion <input type="checkbox" checked={state.reducedMotion} onChange={e => set('reducedMotion', e.target.checked)} /></label>
    </section>
    <section className="panel settings"><h2>Inference</h2>
      <label>Performance mode <select value={state.performance} onChange={e => set('performance', e.target.value)}>
        <option value="eco">Eco</option><option value="balanced">Balanced</option><option value="performance">Performance</option><option value="quality">Quality</option></select></label>
      <label>Compute backend <select value={state.backend} onChange={e => setState(s => ({ ...s, backend: e.target.value, devices: '' }))}>
        <option value="auto">Automatic</option><option value="cpu">CPU</option><option value="vulkan">Vulkan</option>
        {hardware?.cuda?.length > 0 && <option value="cuda">CUDA</option>}</select></label>
      {hardware?.cuda.length === 0 && hardware?.adapters.some(name => /nvidia/i.test(name)) &&
        <div className="advanced-row"><span>Optional NVIDIA CUDA acceleration</span>
          <button className="soft" disabled={installing} onClick={async () => {
            setInstalling(true);
            try { await installCuda(); } finally { setInstalling(false); }
          }}>{installing ? <Spin /> : <DownloadSimple size={16} />}
            {installing ? 'Installing CUDA' : 'Download CUDA · 762 MB'}</button>
        </div>}
      {devices.length > 1 && state.backend !== 'cpu' && <div className="advanced-row"><span>Graphics devices</span><div className="device-options">
        {devices.map(device => <label key={device.id}><input type="checkbox" checked={chosen.includes(device.id)} onChange={() =>
          set('devices', (chosen.includes(device.id) ? chosen.filter(id => id !== device.id) : [...chosen, device.id]).join(','))} />
          {device.name}</label>)}<small>Leave all clear to select automatically.</small></div></div>}
      <label>Conversation window <select value={state.context} onChange={e => set('context', Number(e.target.value))}>
        {[0, 512, 1024, 2048, 4096, 8192, 16384, 32768].map(num => <option key={num} value={num}>{num ? num.toLocaleString() + ' tokens' : 'Automatic'}</option>)}</select></label>
      <label>Maximum reply length <input type="number" min="32" max="8192" value={state.maxTokens}
        onChange={e => set('maxTokens', Number(e.target.value))} /></label>
      <label>Creativity <span className="range-wrap"><input type="range" min="0" max="2" step="0.05" value={state.temperature}
        aria-label="Creativity" onChange={e => set('temperature', Number(e.target.value))} />{state.temperature.toFixed(2)}</span></label>
      <p className="subtle">Unload the current model from Performance to apply engine changes.</p>
    </section>
    <section className="panel settings"><h2>Local data</h2>
      <label>Use saved memories in chat <input type="checkbox" checked={state.useMemory} onChange={e => set('useMemory', e.target.checked)} /></label>
      <div className="inline-actions">
        <button className="soft" onClick={() => act(() => call('folder'))}><FolderOpen size={16} /> Data and logs</button>
        <button className="soft" onClick={() => act(() => call('folder', { kind: 'models' }))}><HardDrive size={16} /> Model folder</button>
        <button className="soft" onClick={() => act(() => call('backup'))}><Export size={16} /> Back up database</button>
      </div>
    </section>
  </div></Transition>;
}

function Confirmation({ dialog, close, act }) {
  const [value, setValue] = useState(dialog.initial ?? '');
  return <div className="modal-backdrop" onClick={event => event.target === event.currentTarget && close()}>
    <motion.form role="dialog" aria-modal="true" aria-label={dialog.title} className="modal"
      initial={{ opacity: 0, scale: .98 }} animate={{ opacity: 1, scale: 1 }} onSubmit={event => {
        event.preventDefault();
        close();
        act(() => dialog.run(value));
      }}>
      <h2>{dialog.title}</h2>{dialog.text && <p>{dialog.text}</p>}
      {dialog.initial != null && <input aria-label="New title" value={value} onChange={e => setValue(e.target.value)} autoFocus required maxLength={120} />}
      <div className="inline-actions"><button className="soft" type="button" onClick={close}>Cancel</button>
        <button className="primary" type="submit">{dialog.label}</button></div>
    </motion.form>
  </div>;
}

createRoot(document.getElementById('root')).render(<App />);
