import { createRoot } from 'react-dom/client';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AnimatePresence, MotionConfig, motion } from 'motion/react';
import { ArrowDown, ArrowRight, ArrowUp, BookmarkSimple, ChatCircleDots, Copy,
  DownloadSimple, Export, FolderOpen, Gauge, GitBranch, HardDrive, List,
  Note, PencilSimple, Plus, Repeat, SealCheck, SlidersHorizontal, TerminalWindow, Square, Stack,
  Trash, UserCircle, WarningCircle, X } from '@phosphor-icons/react';
import { MarkdownReply } from './markdown';
import { Agent } from './agent';
import { backendName, bytes, call, subscribe } from './native';
import { ActiveLabel, DownloadRow, Empty, HardwarePanel, Heading, Mark, Onboarding, Spin, Tool, Transition } from './ui';
import { CharacterBadge, Characters } from './characters';
import { Models } from './library';
import './style.css';

const pages = [
  ['chat', 'Chat', ChatCircleDots], ['agent', 'Agent', TerminalWindow], ['models', 'Model library', Stack], ['characters', 'Characters', UserCircle],
  ['downloads', 'Downloads', DownloadSimple], ['performance', 'Performance', Gauge],
  ['memory', 'Memory', Note], ['settings', 'Settings', SlidersHorizontal],
];
const starters = [
  ['Explain a topic', 'Explain a topic I’m curious about in plain language. Ask me which one.'],
  ['Write something', 'Help me write a clear, friendly email. Ask me who it’s for and what I want to say.'],
  ['Work through code', 'Help me understand a piece of code. Ask me to paste it and tell you what I’m trying to do.'],
];
const blank = { chats: [], models: [], jobs: [], memories: [], presets: [], active: null, last: null, reasoning: {}, update: null };

function App() {
  const [state, setState] = useState(blank);
  const [prefs, setPrefs] = useState(null);
  const [page, setPage] = useState('chat');
  const [setup, setSetup] = useState(false);
  const [profileReviewed, setProfileReviewed] = useState(false);
  const [firstProfile, setFirstProfile] = useState(null);
  const [booted, setBooted] = useState(false);
  const [hardware, setHardware] = useState(null);
  const [systemSample, setSystemSample] = useState(null);
  const [agentToolbar, setAgentToolbar] = useState(null);
  const [agentSelection, setAgentSelection] = useState(null);
  const [agentChatId, setAgentChatId] = useState('');
  const [agentWorking, setAgentWorking] = useState(false);
  const [chatFilter, setChatFilter] = useState('all');
  const [catalog, setCatalog] = useState([]);
  const [checking, setChecking] = useState(false);
  const [chosen, setChosen] = useState([]);
  const [modelId, setModelId] = useState('');
  const [chatId, setChatId] = useState('');
  const [characterFocus, setCharacterFocus] = useState('');
  const [messages, setMessages] = useState([]);
  const [draft, setDraft] = useState('');
  const [pending, setPending] = useState(null);
  const [followReply, setFollowReply] = useState(false);
  const [stage, setStage] = useState('');
  const [notice, setNotice] = useState(null);
  const [sidebar, setSidebar] = useState(true);
  const [effortOpen, setEffortOpen] = useState(false);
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
      setProfileReviewed(Boolean(boot.profileReviewed));
      const latestChat = boot.chats.find(chat => !chat.workspace);
      setModelId(latestChat?.model || boot.models.find(model => model.installed)?.id || '');
      if (latestChat) setChatId(latestChat.id);
      if (boot.systemSample) setSystemSample(current => current || boot.systemSample);
      setBooted(true);
      refreshHardware();
    }).catch(e => notify(e.message, true));
    return () => { live = false; };
  }, [refreshHardware]);

  useEffect(() => {
    if (!setup || !hardware || profileReviewed) return;
    let current = true;
    act(async () => {
      const recommendation = await call('setup.profile');
      if (current) setFirstProfile(recommendation);
    });
    return () => { current = false; };
  }, [setup, hardware, profileReviewed, act]);

  async function chooseFirstProfile(apply) {
    setPrefs(await call('setup.profile.save', { apply }));
    setFirstProfile(null);
    setProfileReviewed(true);
  }

  useEffect(() => subscribe((event, data) => {
    if (event === 'agent.chat') {
      setState(s => ({ ...s, chats: [data, ...s.chats.filter(chat => chat.id !== data.id)] }));
      setAgentChatId(data.id);
      setStage('');
    }
    if (event === 'hardware.sample') {
      setHardware(data.hardware);
      setSystemSample(data);
    }
    if (event === 'hardware.sampleFailed') setSystemSample({ at: data.at, failed: true });
    if (event === 'stage') setStage(data.text);
    if (event === 'update.state') setState(s => ({ ...s, update: data }));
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
      if (!data.reasoning) setStage('');
      setPending(previous => {
        if (previous?.id !== data.id) return previous;
        const field = data.reasoning ? 'reasoning' : 'reply';
        return { ...previous, [field]: (previous[field] || '') + data.text };
      });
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
    if (followReply && box) box.scrollTop = box.scrollHeight;
  }, [messages, pending, followReply]);

  useEffect(() => {
    document.documentElement.dataset.theme = prefs?.theme || 'dark';
    document.documentElement.dataset.motion = prefs?.reducedMotion ? 'reduce' : 'system';
  }, [prefs]);

  const installed = state.models.filter(model => model.installed);
  const model = installed.find(item => item.id === modelId) || installed[0];
  const advertisedEffort = state.reasoning?.[model?.id] || [];
  const effortLevels = model ? [...new Set(['none', ...(advertisedEffort.length ? advertisedEffort : ['low', 'medium', 'high'])])] : [];
  const active = state.active;
  const rootChat = state.chats.find(chat => chat.id === chatId);
  const character = state.presets.find(profile => profile.id === rootChat?.profile && profile.kind === 'character');
  const profiles = new Map(state.presets.map(profile => [profile.id, profile]));
  const chatType = chat => chat.workspace ? 'agent' : chat.profile && profiles.get(chat.profile)?.kind !== 'assistant' ? 'character' : 'chat';
  const filteredChats = state.chats.filter(chat => chatFilter === 'all' || chatType(chat) === chatFilter);
  const characterGroups = filteredChats.reduce((groups, chat) => {
    if (chatFilter !== 'character') return groups;
    if (!groups.has(chat.profile)) groups.set(chat.profile, []);
    groups.get(chat.profile).push(chat);
    return groups;
  }, new Map());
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
    if (chat.workspace) {
      if (agentWorking && chat.id !== agentChatId) return;
      if (chat.id !== agentChatId) setAgentSelection({ chat });
      navigate('agent');
      return;
    }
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
      if (event.key === 'Escape') { setDialog(null); setEffortOpen(false); }
    };
    window.addEventListener('keydown', handler);
    return () => window.removeEventListener('keydown', handler);
  }, [booted, pending, act]);

  useEffect(() => {
    if (!effortOpen) return;
    const close = event => {
      if (!event.target.closest('.effort-popup') && !event.target.closest('.effort-trigger')) setEffortOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [effortOpen]);

  async function send(event) {
    event?.preventDefault();
    const text = draft.trim();
    if (!text || !model || pending) return;
    setDraft('');
    setFollowReply(false);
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

  async function continueReply(turn) {
    if (!chatId || !model || pending) return;
    const id = chatId;
    setPending({ id, targetId: turn.id, reply: '' });
    setFollowReply(false);
    await act(async () => {
      try {
        const result = await call('chat.continue', { id, model: model.id, reply: turn.id });
        if (current.current === id) setMessages(await call('chat.messages', { id }));
        await refreshState();
        setState(s => ({ ...s, last: result }));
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
  function rename(chat) {
    if (!chat) return;
    setDialog({
      title: 'Rename chat', label: 'Save name', initial: chat.title,
      run: async (title) => { await call('chat.rename', { id: chat.id, title }); await refreshState(); },
    });
  }
  function removeChat(chat) {
    if (!chat) return;
    confirm('Delete this conversation?', 'This removes its messages from this PC.', async () => {
      await call('chat.delete', { id: chat.id });
      setChatId(currentChat => currentChat === chat.id ? '' : currentChat);
      if (agentChatId === chat.id) setAgentSelection({ chat: null });
      await refreshState();
    }, 'Delete chat');
  }

  async function branch(turn) {
    const copy = await call('chat.branch', { id: chatId, until: turn.id });
    await refreshState();
    await selectChat(copy);
  }

  function rememberTurn(turn) {
    if (!character) return;
    const excerpt = turn.text.trim().slice(0, 1600);
    const text = 'This note will be available in future chats with ' + character.name + '.' +
      (turn.text.length > 1600 ? ' It contains the first 1,600 characters of this message.' : '');
    setDialog({ title: 'Save character memory', text, label: 'Save memory', run: async () => {
      await call('character.remember', { profile: character.id, text: excerpt });
      notify('Saved to ' + character.name + '’s memory.');
    } });
  }

  async function applyPrefs(next) {
    const value = await call('settings', { ...next, maxTokens: next.maxTokens === '' ? 32 : next.maxTokens });
    setPrefs(value);
    notify('Settings saved.');
  }

  function setEffort(value) {
    setPrefs(previous => previous ? { ...previous, reasoningEffort: value } : previous);
    act(async () => setPrefs(await call('settings.effort', { value })));
  }

  function renderRecent(chat) {
    const type = chatType(chat);
    return <div className="recent-row" key={chat.id}>
      <button className={(page === 'chat' && chat.id === chatId) || (page === 'agent' && chat.id === agentChatId) ? 'chosen-chat' : ''}
        disabled={type === 'agent' && agentWorking && chat.id !== agentChatId} title={chat.title} onClick={() => selectChat(chat)}>
        {type === 'agent' ? <TerminalWindow size={15} /> : <ChatCircleDots size={15} />}<span>{chat.title}</span>
        {type === 'agent' && <small className="agent-chat-tag">Agent</small>}
        {type === 'character' && chatFilter === 'all' && <small className="character-chat-tag">Character</small>}
      </button>
      <div className="recent-actions">
        <Tool icon={PencilSimple} label={'Rename ' + chat.title} onClick={() => rename(chat)} />
        <Tool icon={Trash} label={'Delete ' + chat.title} disabled={pending?.id === chat.id || (agentWorking && agentChatId === chat.id)}
          onClick={() => removeChat(chat)} />
      </div>
    </div>;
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
            <select className="chat-filter-select" aria-label="Filter recent chats" value={chatFilter}
              onChange={event => setChatFilter(event.target.value)}>
              <option value="all">All chats</option><option value="chat">Normal chats</option>
              <option value="agent">Agent chats</option><option value="character">Character chats</option>
            </select>
            {filteredChats.length === 0 && <p>No conversations in this view.</p>}
            {(chatFilter === 'character' ? [...characterGroups].map(([id, chats]) =>
              <details className="character-chat-group" key={id} open={chats.some(chat => chat.id === chatId) || undefined}>
                <summary>{profiles.get(id)?.name || 'Removed character'} <small>{chats.length}</small></summary>
                {chats.map(renderRecent)}
              </details>) : filteredChats.map(renderRecent))}
          </div>
          <div className="offline"><span className="status-dot ready" /> Runs on this PC</div>
        </aside>
        <main className="workspace">
          <header className="topbar"><div className="topbar-start">
            <Tool label={sidebar ? 'Hide sidebar' : 'Show sidebar'} icon={List} onClick={() => setSidebar(s => !s)} />
            <span>{page === 'chat' && character ? character.name : pages.find(item => item[0] === page)?.[1]}</span></div>
            <div className="topbar-end"><UpdateIcon update={state.update} onCheck={() => act(() => call('update.check'))}
              onInstall={() => act(() => call('update.install'))} /><ActiveLabel active={active} stage={stage} />
              {page === 'agent' && <div ref={setAgentToolbar} />}
              {page === 'chat' && rootChat && <div className="topbar-tools">
                {character && <Tool icon={BookmarkSimple} label={'Open ' + character.name + '’s memory'}
                  onClick={() => { setCharacterFocus(character.id); navigate('characters'); }} />}
                <Tool icon={PencilSimple} label="Rename chat" onClick={() => rename(rootChat)} disabled={Boolean(pending)} />
                <Tool icon={Export} label="Export chat" onClick={() => act(() => call('export', { id: chatId }))} />
                <Tool icon={Trash} label="Delete chat" onClick={() => removeChat(rootChat)} disabled={Boolean(pending)} />
              </div>}
            </div>
          </header>
          {page === 'chat' && <section className="chat-surface" aria-label="Conversation">
            <div className="chat-scroll" ref={visible} onScroll={event => {
              const box = event.currentTarget;
              if (followReply && box.scrollHeight - box.scrollTop - box.clientHeight > 48) setFollowReply(false);
            }}>
              {messages.length === 0 && pending?.id !== chatId ? <Transition className="chat-hero">
                <div className="chat-identity">{character ? <CharacterBadge character={character} className="character-hero-avatar" /> : <Mark />}
                  <span className="orbit" aria-hidden="true" /></div>
                <h1>{character ? 'Chat with ' + character.name : 'What would you like to do?'}</h1>
                <p>{model ? character?.description || (character ? 'Send a message to start.' : 'Ask a question, get unstuck, or work through an idea.') : 'Pick a model to start chatting on this PC.'}</p>
                {model ? !character && <div className="starter-row">{starters.map(([title, text]) =>
                  <button key={title} className="soft" onClick={() => { setDraft(text); composer.current?.focus(); }}>{title} <ArrowRight size={15} /></button>)}</div> :
                  <div className="starter-row"><button className="primary" onClick={() => navigate('models')}>Find a model <ArrowRight size={17} /></button>
                    <button className="soft" onClick={importFile}><FolderOpen size={16} /> Import GGUF</button></div>}
              </Transition> : <div className="conversation">
                {messages.map((turn, index) => {
                  const extending = pending?.id === chatId && pending.targetId === turn.id;
                  const canContinue = !pending && !working && model && turn.role === 'assistant' &&
                    index === messages.length - 1 && turn.stats?.canContinue;
                  return <Bubble key={turn.id} turn={extending ? { ...turn, text: turn.text + pending.reply } : turn}
                    character={character} streaming={extending} validating={extending} liveReasoning={extending ? pending.reasoning : undefined}
                    resume={canContinue ? () => continueReply(turn) : undefined}
                    remember={character ? () => rememberTurn(turn) : undefined} branch={() => act(() => branch(turn))} notify={notify} />;
                })}
                {pending?.id === chatId && !pending.targetId && <><Bubble turn={{ role: 'user', text: pending.text }} notify={notify} />
                  <Bubble turn={{ role: 'assistant', text: pending.reply }} character={character} waiting={!pending.reply}
                    streaming liveReasoning={pending.reasoning} notify={notify} /></>}
              </div>}
            </div>
            <div className="composer-wrap">
              {(messages.length > 0 || pending?.id === chatId) && <div className="chat-follow">
                <button className="soft" type="button" onClick={() => {
                  const box = visible.current;
                  if (box) box.scrollTop = box.scrollHeight;
                  setFollowReply(Boolean(pending));
                }}><ArrowDown size={15} /> {followReply && pending ? 'Following reply' : 'Jump to latest'}</button>
              </div>}
              <form className="composer" onSubmit={send}>
                <textarea ref={composer} aria-label="Message" placeholder={model ? 'Message ' + (character?.name || 'HereSprint') : 'Install a model to start chatting'}
                  value={draft} onChange={event => setDraft(event.target.value)} disabled={!model || working}
                  maxLength={24000} onKeyDown={event => {
                    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
                      event.preventDefault();
                      send();
                    }
                  }} />
                <div className="composer-controls">
                  <div className="composer-pick">
                    <select aria-label="Model for chat" disabled={!installed.length || !!pending || working} value={model?.id || ''}
                      onChange={event => { setModelId(event.target.value); setEffortOpen(false); }}>
                      {!installed.length && <option value="">No model selected</option>}
                      {installed.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
                    </select>
                    {effortLevels.length > 0 && <button type="button" className={'effort-trigger' + (effortOpen ? ' open' : '')}
                      aria-haspopup="dialog" aria-expanded={effortOpen} disabled={!model || working}
                      title="Set reasoning effort" onClick={() => setEffortOpen(open => !open)}>
                      <SlidersHorizontal size={14} /><span>{effortTitle(prefs?.reasoningEffort || 'medium')}</span>
                    </button>}
                  </div>
                  {pending ? <button type="button" className="send stop" aria-label="Stop generation" onClick={() => act(() => call('chat.stop'))}>
                    <Square weight="fill" size={15} /></button> : <button className="send" type="submit" aria-label="Send message"
                      disabled={!draft.trim() || !model || working}><ArrowUp weight="bold" size={20} /></button>}
                </div>
                {effortOpen && effortLevels.length > 0 && <div className="effort-popup" role="dialog" aria-label="Reasoning effort">
                  <div className="effort-popup-head"><span>Reasoning effort</span><strong>{effortTitle(prefs?.reasoningEffort || 'medium')}</strong></div>
                  <EffortSlider levels={effortLevels} value={prefs?.reasoningEffort || 'medium'}
                    disabled={!model || working} onCommit={setEffort} />
                  <p className="effort-hint">The thinking budget adapts to the prompt and available context. HereSprint still interrupts repeating thoughts.</p>
                </div>}
              </form>
              <span className="composer-note">Your chats stay on this PC.</span>
            </div>
          </section>}
          {page === 'models' && <Models entries={catalog} models={installed} jobs={state.jobs} loading={checking} refresh={refreshHardware}
            act={act} install={ids => act(() => queue(ids))} importFile={importFile}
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
          {page === 'performance' && <Performance {...reportOptions} systemSample={systemSample} model={model} working={working || !!pending}
            act={act} start={() => setWorking(true)} end={() => { setWorking(false); setStage(''); }} />}
          {page === 'memory' && <Memory notes={state.memories} enabled={prefs.useMemory}
            act={act} update={notes => setState(s => ({ ...s, memories: notes }))} confirm={confirm} />}
          {page === 'characters' && <Characters characters={state.presets.filter(profile => profile.kind === 'character')}
            agents={state.presets.filter(profile => profile.kind === 'assistant')}
            focused={characterFocus} focus={setCharacterFocus} act={act} open={preset => newChat(preset)}
            openAgent={profile => {
              if (agentWorking) return;
              setAgentSelection({ chat: null, profile });
              navigate('agent');
            }}
            update={presets => setState(s => ({ ...s, presets }))} confirm={confirm} />}
          <Agent visible={page === 'agent'} models={installed} activeModel={model} toolbar={agentToolbar}
            profiles={state.presets.filter(profile => profile.kind === 'assistant')}
            selection={agentSelection} onChatId={setAgentChatId} onWorking={setAgentWorking} />
          {page === 'settings' && <Settings key={JSON.stringify(prefs)} prefs={prefs} hardware={hardware} appLock={state.appLock}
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
    {setup && firstProfile && !profileReviewed && <div className="modal-backdrop">
      <section role="dialog" aria-modal="true" aria-labelledby="first-profile-title" className="modal first-profile">
        <Mark small />
        <h2 id="first-profile-title">Recommended settings</h2>
        <p><strong>{profileLabel(firstProfile.mode)}</strong> is recommended for this PC. {firstProfile.reason}</p>
        <p className="subtle">HereSprint can choose the graphics backend, conversation window, and reply length for each model.</p>
        <div className="inline-actions">
          <button className="soft" onClick={() => act(() => chooseFirstProfile(false))}>Keep current settings</button>
          <button className="primary" autoFocus onClick={() => act(() => chooseFirstProfile(true))}>Apply recommended</button>
        </div>
      </section>
    </div>}
    {dialog && <Confirmation dialog={dialog} close={() => setDialog(null)} act={act} />}
  </MotionConfig>;
}

function profileLabel(profile) {
  return { eco: 'Eco', balanced: 'Balanced', performance: 'Performance', quality: 'Quality' }[profile] || 'Balanced';
}

function Bubble({ turn, character, remember, branch, notify, waiting, streaming, resume, liveReasoning, validating }) {
  const fromUser = turn.role === 'user';
  const reasoning = [turn.reasoning, liveReasoning].filter(Boolean).join('\n\n');
  return <article className={'bubble ' + (fromUser ? 'user' : 'assistant')}>
    {!fromUser && (character ? <CharacterBadge character={character} className="character-message-avatar" /> : <Mark small />)}
    <div className="bubble-body">
      {!fromUser && <span className="speaker">{character?.name || 'HereSprint'}</span>}
      {!fromUser && reasoning.trim() && <details className="model-reasoning">
        <summary>Model thinking</summary>
        <pre>{reasoning}</pre>
      </details>}
      {waiting ? <div className="thinking"><span /><span /><span /><span className="sr-only">Preparing response</span></div> :
        fromUser ? <div className="plain-message">{turn.text}</div> :
        <div className="formatted-reply"><MarkdownReply text={turn.text} />
          {streaming && <span className="cursor" aria-hidden="true" />}</div>}
      {turn.stats && !streaming && <ReplyMetrics stats={turn.stats} />}
      {validating && <p className="subtle" role="status">Preparing and checking continuation…</p>}
      {resume && <button className="soft continue-reply" type="button" onClick={resume}>
        <ArrowDown size={16} /> Continue response
      </button>}
      {!waiting && !streaming && <div className="bubble-tools">
        <Tool icon={Copy} label="Copy message" onClick={async () => {
          try { await navigator.clipboard.writeText(turn.text); notify('Message copied.'); }
          catch { notify('Select the text to copy the message.', true); }
        }} />
        {branch && <Tool icon={GitBranch} label="Branch at this message" onClick={branch} />}
        {remember && <Tool icon={BookmarkSimple} label={'Save to ' + character.name + '’s memory'} onClick={remember} />}
      </div>}
    </div>
  </article>;
}

function effortTitle(value) {
  return String(value || 'medium').charAt(0).toUpperCase() + String(value || 'medium').slice(1);
}

function formatLastChecked(value) {
  if (!value) return 'Not checked yet';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'Not checked yet';
  const time = date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  return date.toDateString() === new Date().toDateString() ? 'Last check ' + time
    : 'Last check ' + date.toLocaleDateString([], { month: 'short', day: 'numeric' }) + ' ' + time;
}

function UpdateIcon({ update, onCheck, onInstall }) {
  const status = update?.status || 'idle';
  const percent = status === 'ready' ? 100 : Math.max(0, Math.min(100, update?.progress || 0));
  const busy = ['checking', 'downloading', 'installing'].includes(status);
  const label = status === 'checking' ? 'Checking for updates' :
    status === 'downloading' ? 'Downloading v' + update.version + ' · ' + percent + '%' :
    status === 'ready' ? 'Install v' + update.version :
    status === 'installing' ? 'Starting installer' :
    status === 'error' ? 'Update check failed' : 'Up to date';
  const title = label + ' · ' + formatLastChecked(update?.lastChecked) +
    (update?.error ? ' · ' + update.error : '') +
    (status === 'ready' ? ' · Click to install' : status === 'idle' || status === 'error' ? ' · Click to check now' : '');
  return <button type="button" className={'update-icon ' + status} disabled={busy} title={title} aria-label={title}
    onClick={status === 'ready' ? onInstall : onCheck}>
    <span className="update-ring" style={{ '--p': percent + '%' }} aria-hidden="true">
      {status === 'checking' || status === 'installing' ? <Spin size={14} /> :
        <DownloadSimple size={14} weight={status === 'ready' ? 'bold' : 'regular'} />}
    </span>
  </button>;
}

function EffortSlider({ levels, value, onCommit, disabled }) {
  const [draft, setDraft] = useState(value);
  useEffect(() => { setDraft(value); }, [value]);
  const found = levels.findIndex(level => level.toLowerCase() === String(draft).toLowerCase());
  const index = found >= 0 ? found : Math.max(0, levels.findIndex(level => level.toLowerCase() === 'medium'));
  const percent = levels.length > 1 ? index * 100 / (levels.length - 1) : 100;
  const commit = next => {
    setDraft(next);
    if (next.toLowerCase() !== String(value).toLowerCase()) onCommit(next);
  };
  return <div className="effort-slider" role="group" aria-label="Reasoning effort options">
    <div className="effort-range" style={{ '--effort': percent + '%' }}>
      <input type="range" min="0" max={levels.length - 1} step="1" value={index} disabled={disabled}
        aria-label="Reasoning effort" aria-valuetext={levels[index]}
        onChange={event => setDraft(levels[Number(event.target.value)])}
        onPointerUp={() => commit(draft)} onKeyUp={() => commit(draft)} onTouchEnd={() => commit(draft)} onBlur={() => commit(draft)} />
      <div className="effort-ticks" aria-hidden="true">{levels.map((level, i) => <span key={level}
        className={i <= index ? 'on' : ''} style={{ left: levels.length > 1 ? (i * 100 / (levels.length - 1)) + '%' : '50%' }} />)}</div>
    </div>
    <div className="effort-labels">{levels.map((level, i) => <button type="button" key={level} disabled={disabled}
      className={i === index ? 'on' : ''} onClick={() => commit(level)}>{level}</button>)}</div>
  </div>;
}

function ReplyMetrics({ stats }) {
  return <div className="reply-metrics" aria-label="Reply performance">
    {stats.tokensPerSecond > 0 && <strong>{stats.tokensPerSecond.toFixed(1)} tokens/s</strong>}
    {stats.tokens > 0 && <span>{stats.tokens} generated tokens</span>}
    {stats.finishReason === 'length' && stats.tokenBudget > 0 &&
      <span title="Available after the prompt for the last generation">Last pass limit {stats.tokenBudget.toLocaleString()} tokens · {stats.context.toLocaleString()} context</span>}
    {stats.promptPerSecond > 0 && <span>{stats.promptPerSecond.toFixed(1)} prompt tokens/s</span>}
    {stats.firstTokenSeconds > 0 && <span>{stats.firstTokenSeconds.toFixed(2)} s to first text</span>}
    {stats.elapsedSeconds > 0 && <span>{stats.elapsedSeconds.toFixed(2)} s total</span>}
    {stats.backend && <span>{backendName(stats.backend)}{stats.device && stats.device !== 'none' ? ' · ' + stats.device : ''}</span>}
    {stats.modelLayers != null && <span>{stats.gpuLayers}/{stats.modelLayers} GPU layers</span>}
  </div>;
}

function Performance({ active, hardware, checking, refreshHardware, last, model, working, start, end, act, systemSample }) {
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
          {active?.profile && <div><dt>Active profile</dt><dd>{profileLabel(active.profile)} · {active.threads} CPU threads · batch {active.batch}</dd></div>}
          {active?.promptLookup && <div><dt>Acceleration</dt><dd>Prompt lookup</dd></div>}
          <div><dt>Load time</dt><dd>{active ? active.loadSeconds.toFixed(1) + ' s' : '—'}</dd></div>
          <div><dt>Last reply speed</dt><dd>{last?.tokensPerSecond ? last.tokensPerSecond.toFixed(1) + ' tokens/s' : '—'}</dd></div>
          <div><dt>First token</dt><dd>{last?.firstTokenSeconds ? last.firstTokenSeconds.toFixed(2) + ' s' : '—'}</dd></div>
        </dl>
        <button className="soft" disabled={!active || working} onClick={() => act(() => call('model.unload'))}>Unload model</button>
      </section>
    </div>
    <section className="panel benchmark">
      <h2>Automatic system benchmark</h2>
      <p className="subtle">Samples CPU speed, memory copy speed and available RAM, VRAM and storage every minute.</p>
      {systemSample?.failed ? <p className="subtle">The last check failed. HereSprint will retry automatically.</p> :
        systemSample ? <dl className="stat-lines">
          <div><dt>Last check</dt><dd>{new Date(systemSample.at).toLocaleTimeString()}</dd></div>
          <div><dt>Single-thread integer test</dt><dd>{Math.round(systemSample.integerMillionPerSecond)} million iterations/s</dd></div>
          <div><dt>Memory copy test</dt><dd>{Math.round(systemSample.copyMiBPerSecond).toLocaleString()} MiB/s</dd></div>
        </dl> : <p className="subtle">Collecting the first sample…</p>}
    </section>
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

function Settings({ prefs, hardware, save, act, installCuda, appLock }) {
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
      <p className="subtle">{{
        eco: 'Fewer CPU threads, smaller batches, and more graphics memory reserved for other apps.',
        balanced: 'Moderate CPU and graphics usage for everyday chat.',
        performance: 'More CPU threads, larger prompt batches, and more aggressive graphics offload.',
        quality: 'Prioritizes a larger automatic conversation window.'
      }[state.performance]}</p>
      {state.performance === 'performance' && <label>Experiment with prompt-lookup acceleration
        <input type="checkbox" checked={Boolean(state.promptLookup)} onChange={e => set('promptLookup', e.target.checked)} /></label>}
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
        {[0, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536, 131072].map(num => <option key={num} value={num}>{num ? num.toLocaleString() + ' tokens' : 'Automatic'}</option>)}</select></label>
      <label>Automatic reply length <input type="checkbox" checked={state.maxTokens === 0}
        onChange={e => set('maxTokens', e.target.checked ? 0 : 8192)} /></label>
      {state.maxTokens !== 0 && <label>Maximum reply length <input type="number" min="32" max="65536" value={state.maxTokens}
        onChange={e => set('maxTokens', e.target.value === '' ? '' : Math.max(1, Number(e.target.value)))} /></label>}
      <p className="subtle">The conversation window includes the prompt, history, and reply. Automatic settings choose a budget from the model and available memory.</p>
      <label>Creativity <span className="range-wrap"><input type="range" min="0" max="2" step="0.05" value={state.temperature}
        aria-label="Creativity" onChange={e => set('temperature', Number(e.target.value))} />{state.temperature.toFixed(2)}</span></label>
      <p className="subtle">Engine changes apply the next time you send a message.</p>
    </section>
    <section className="panel settings"><h2>Local data</h2>
      <label>Use saved memories in chat <input type="checkbox" checked={state.useMemory} onChange={e => set('useMemory', e.target.checked)} /></label>
      <div className="inline-actions">
        <button className="soft" onClick={() => act(() => call('folder'))}><FolderOpen size={16} /> Data and logs</button>
        <button className="soft" onClick={() => act(() => call('folder', { kind: 'models' }))}><HardDrive size={16} /> Model folder</button>
        <button className="soft" onClick={() => act(() => call('backup'))}><Export size={16} /> Back up database</button>
      </div>
    </section>
    <section className="panel settings"><h2>App lock</h2>
      <p className="subtle">{appLock
        ? 'Chats, character data, profile pictures, and logs are protected on this PC.'
        : 'Set a password to encrypt chats, character data, profile pictures, and logs. You can also enable Windows Hello if it is available.'}</p>
      <button className="soft" type="button" onClick={() => act(() => call(appLock ? 'lock.now' : 'lock.configure'))}>
        {appLock ? 'Lock now' : 'Set up app lock'}
      </button>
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
