import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { ArrowUp, FileText, FolderOpen, Plus, ShieldCheck, Square, TerminalWindow } from '@phosphor-icons/react';
import { call, subscribe } from './native';
import { MarkdownReply } from './markdown';
import { CharacterBadge } from './characters';

export function Agent({ visible, models, activeModel, toolbar, selection, onChatId, onWorking, profiles = [] }) {
  const [chatId, setChatId] = useState('');
  const [opening, setOpening] = useState(false);
  const [folder, setFolder] = useState('');
  const [model, setModel] = useState('');
  const [profile, setProfile] = useState('');
  const [access, setAccess] = useState('review');
  const [prompt, setPrompt] = useState('');
  const [turns, setTurns] = useState([]);
  const [working, setWorking] = useState(false);
  const [review, setReview] = useState(null);
  const [approvalPending, setApprovalPending] = useState(false);
  const [error, setError] = useState('');
  const [seconds, setSeconds] = useState(0);
  const start = useRef(0);
  const running = useRef(false);
  const scroll = useRef(null);
  const follow = useRef(true);
  const selected = models.find(item => item.id === model) || activeModel || models[0];
  const custom = profiles.find(item => item.id === profile);
  const project = folder.split(/[\\/]/).pop();
  const canSend = folder && selected && prompt.trim() && !working && !opening;

  useEffect(() => {
    if (!selection) return;
    let current = true;
    const chat = selection.chat;
    setProfile(chat?.profile || selection.profile || '');
    setError('');
    setTurns([]);
    setPrompt('');
    setAccess('review');
    setFolder('');
    setChatId('');
    onChatId('');
    follow.current = true;
    if (!chat) { setOpening(false); return; }
    setOpening(true);
    call('agent.open', { id: chat.id }).then(result => {
      if (!current) return;
      setTurns(result.turns);
      setFolder(result.folder || '');
      setChatId(chat.id);
      onChatId(chat.id);
      setModel(chat.model || '');
      if (!result.folder) setError('The saved project folder is unavailable. Choose a project folder to start a new conversation.');
    }).catch(e => { if (current) setError(e.message); })
      .finally(() => { if (current) setOpening(false); });
    return () => { current = false; };
  }, [selection, onChatId]);

  function updateLast(change) {
    setTurns(list => list.length ? [...list.slice(0, -1), change(list.at(-1))] : list);
  }

  useEffect(() => subscribe((event, data) => {
    if (event === 'agent.activity') updateLast(turn => ({ ...turn, items: [...turn.items, data],
      savedFiles: data.savedPath ? [...new Set([...turn.savedFiles, data.savedPath])] : turn.savedFiles }));
    if (event === 'agent.review') setReview(data);
  }), []);

  useEffect(() => {
    if (!working) return;
    const timer = setInterval(() => setSeconds(Math.floor((Date.now() - start.current) / 1000)), 1000);
    return () => clearInterval(timer);
  }, [working]);

  useLayoutEffect(() => {
    const pane = scroll.current;
    if (visible && pane && follow.current) pane.scrollTop = pane.scrollHeight;
  }, [visible, turns, review]);

  async function perform(action) {
    setError('');
    try { await action(); }
    catch (e) { if (!e.cancelled) setError(e.message); }
  }

  async function ask(event) {
    event.preventDefault();
    if (!canSend || running.current) return;
    const task = prompt.trim();
    running.current = true;
    follow.current = true;
    setError('');
    setPrompt('');
    setSeconds(0);
    start.current = Date.now();
    setTurns(list => [...list, { prompt: task, items: [], answer: '', savedFiles: [], allowEdits: access !== 'read' }]);
    setWorking(true);
    onWorking(true);
    try {
      const result = await call('agent.start', { id: chatId, model: selected.id, prompt: task, access, profile });
      setChatId(result.chat.id);
      onChatId(result.chat.id);
      updateLast(() => result.turn);
    } catch (e) {
      updateLast(turn => ({ ...turn, stopped: !!e.cancelled, error: e.cancelled ? '' : e.message }));
    } finally {
      updateLast(turn => ({ ...turn, elapsed: turn.elapsed ?? Math.floor((Date.now() - start.current) / 1000) }));
      setWorking(false);
      onWorking(false);
      setReview(null);
      running.current = false;
    }
  }

  async function decide(approve) {
    if (!review || approvalPending) return;
    setApprovalPending(true);
    try {
      await call('agent.review', { id: review.id, approve });
      setReview(value => value?.id === review.id ? null : value);
    } catch (e) { setError(e.message); }
    finally { setApprovalPending(false); }
  }

  return <section className="chat-surface agent-view" hidden={!visible} aria-label="Agent chat">
    {visible && toolbar && createPortal(
      <button type="button" className="soft" disabled={working || opening || !turns.length} onClick={() => {
        setChatId('');
        onChatId('');
        setError('');
        setTurns([]);
        setPrompt('');
      }}><Plus size={16} /> New Agent chat</button>, toolbar)}
    <div ref={scroll} className="chat-scroll agent-scroll" onScroll={event => {
      const pane = event.currentTarget;
      follow.current = pane.scrollHeight - pane.scrollTop - pane.clientHeight < 80;
    }}>
      {turns.length === 0 ? <div className="chat-hero agent-hero">
        {custom ? <CharacterBadge character={custom} className="character-hero-avatar" /> :
          <div className="agent-emblem"><TerminalWindow size={33} weight="duotone" /></div>}
        <h2>{opening ? 'Opening Agent chat…' : project ? 'Work in ' + project : 'What are we building?'}</h2>
        {!opening && <p>{project ? 'Ask a question about this project or request a file change.' : 'Choose a project folder to get started.'}</p>}
      </div> : <div className="agent-thread">{turns.map((turn, index) => {
        const current = working && index === turns.length - 1;
        const elapsed = current ? seconds : turn.elapsed ?? 0;
        return <article key={index} className="agent-turn">
          <p className="agent-request">{turn.prompt}</p>
          <div className="agent-reply">
            {custom && <div className="agent-profile-label"><CharacterBadge character={custom} />{custom.name}</div>}
            <details className="agent-activity">
              <summary>{current ? 'Working' : turn.stopped ? 'Stopped after' : 'Worked for'}{' '}
                {elapsed >= 60 ? Math.floor(elapsed / 60) + 'm ' : ''}{elapsed % 60}s · {turn.items.length} events</summary>
              {turn.items.map((item, step) => <details key={step} className="agent-event">
                <summary><TerminalWindow size={16} /> {item.title}</summary><pre>{item.detail || '(No output)'}</pre>
              </details>)}
            </details>
            {current && review && <section className="panel edit-review" aria-label="Review proposed file change">
              <h2>{review.existed ? 'Review edit' : 'Review new file'}</h2>
              <p className="agent-review-path">{review.path}</p>
              {review.createsFolders && <p className="subtle">Approval also creates the parent folders.</p>}
              {review.existed && <details><summary>Current file</summary><pre>{review.before || '(Empty file)'}</pre></details>}
              <details open><summary>Proposed contents</summary><pre>{review.after || '(Empty file)'}</pre></details>
              <div className="inline-actions">
                <button className="primary" disabled={approvalPending} onClick={() => decide(true)}>
                  {review.existed ? 'Apply edit' : 'Create file'}
                </button>
                <button className="soft" disabled={approvalPending} onClick={() => decide(false)}>Decline</button>
              </div>
            </section>}
            {turn.error && <p className="field-error" role="alert">{turn.error}</p>}
            {turn.answer && <div className="bubble-body agent-answer"><MarkdownReply text={turn.answer} /></div>}
            {turn.savedFiles.length > 0 && <div className="agent-saved">
              {turn.savedFiles.map(path => <span key={path}><FileText size={16} /> Saved {path}</span>)}
            </div>}
            {!current && turn.allowEdits && !turn.savedFiles.length && <p className="subtle agent-no-save">No files saved.</p>}
          </div>
        </article>;
      })}</div>}
    </div>
    <div className="composer-wrap agent-composer-wrap">
      {error && <p className="field-error" role="alert">{error}</p>}
      {access === 'apply' && <p className="agent-auto-note">Agent can save changes in this project without asking.</p>}
      <form className="composer agent-composer" onSubmit={ask}>
        <textarea aria-label="Message Agent" maxLength={4000} rows={2} value={prompt}
          onChange={e => setPrompt(e.target.value)}
          onKeyDown={event => {
            if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
              event.preventDefault();
              event.currentTarget.form.requestSubmit();
            }
          }} placeholder={working ? 'Agent is working…' : 'Ask Agent about your project…'} />
        <div className="composer-controls">
          <div className="agent-options">
            <button type="button" className="soft agent-project" disabled={working || opening} title={folder} onClick={() => perform(async () => {
              const chosen = await call('agent.folder');
              if (chosen && chosen.toLowerCase() !== folder.toLowerCase()) {
                setFolder(chosen);
                setTurns([]);
                setChatId('');
                onChatId('');
                setAccess('review');
                follow.current = true;
              }
            })}><FolderOpen size={17} /><span>{project || 'Choose project'}</span></button>
            <label><ShieldCheck size={17} /><select aria-label="Workspace permission" disabled={working}
              value={access} onChange={e => setAccess(e.target.value)}>
              <option value="review">Review edits</option>
              <option value="read">Read only</option>
              <option value="apply">Apply project edits automatically</option>
            </select></label>
            <select aria-label="Agent model" disabled={working || !models.length} value={selected?.id || ''} onChange={e => setModel(e.target.value)}>
              {!models.length && <option value="">Install a model</option>}
              {models.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
            </select>
            {profiles.length > 0 && <select aria-label="Agent profile" disabled={working || opening || !!chatId}
              value={custom?.id || ''} onChange={e => setProfile(e.target.value)}>
              <option value="">Default agent</option>
              {profiles.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
            </select>}
          </div>
          {working ? <button type="button" className="soft" aria-label="Stop agent" onClick={() => perform(() => call('agent.stop'))}>
            <Square size={17} weight="fill" /></button> :
            <button type="submit" className="primary" aria-label="Send to Agent" disabled={!canSend}><ArrowUp size={18} /></button>}
        </div>
      </form>
    </div>
  </section>;
}
