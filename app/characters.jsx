import { useEffect, useState } from 'react';
import { ArrowLeft, ArrowRight, BookmarkSimple, ChatCircleDots, Note, PencilSimple, Plus, Trash, UserCircle } from '@phosphor-icons/react';
import { call } from './native';
import { Empty, Heading, Spin, Tool, Transition } from './ui';

const blank = { id: '', name: '', description: '', prompt: '', greeting: '', kind: 'character', recallChats: true };
const loadingAvatars = new Map();

export function CharacterBadge({ character, className = '' }) {
  const [image, setImage] = useState(null);
  const id = character.id;
  const key = character.avatarKey;
  useEffect(() => {
    setImage(null);
    if (!id || !key) return;
    const lookup = id + '/' + key;
    if (!loadingAvatars.has(lookup)) {
      const request = call('avatar.read', { id }).catch(() => null).finally(() => loadingAvatars.delete(lookup));
      loadingAvatars.set(lookup, request);
    }
    let current = true;
    loadingAvatars.get(lookup).then(value => { if (current) setImage(value); });
    return () => { current = false; };
  }, [id, key]);
  return <span aria-hidden="true" className={'character-badge ' + className}>
    {image ? <img src={image} alt="" /> :
      Array.from(character.name.trim()).slice(0, 1).join('').toLocaleUpperCase() || <UserCircle size={20} />}
  </span>;
}

export function Characters({ characters, agents, focused, focus, act, open, openAgent, update, confirm }) {
  const [edit, setEdit] = useState(null);
  const [rulesOpen, setRulesOpen] = useState(false);
  const [rules, setRules] = useState('');
  const [rulesMessage, setRulesMessage] = useState('');
  const character = characters.find(item => item.id === focused);
  const change = (key, value) => setEdit(item => ({ ...item, [key]: value }));

  if (character && !edit) return <CharacterMemory key={character.id} character={character} open={open}
    close={() => focus('')} edit={() => setEdit(character)} act={act} confirm={confirm} />;

  function save(event) {
    event.preventDefault();
    act(async () => {
      const { image, ...draft } = edit;
      const presets = await call('preset.save', draft);
      update(presets);
      const saved = edit.kind !== 'character' ? null : edit.id ? presets.find(item => item.id === edit.id) :
        presets.find(item => item.kind === 'character' && !characters.some(existing => existing.id === item.id));
      setEdit(null);
      if (saved) focus(saved.id);
    });
  }

  return <Transition className="page-scroll"><div className="content">
    <Heading title="Characters and agents" text="Create characters with their own memory and customize agents for your projects."
      actions={!edit && <div className="inline-actions">
        <button className="soft" onClick={() => setEdit({ ...blank, kind: 'assistant', recallChats: false })}><Plus size={18} /> New custom agent</button>
        <button className="primary" onClick={() => setEdit(blank)}><Plus size={18} /> New character</button>
      </div>} />
    {edit ? <form className="panel form-stack character-editor" onSubmit={save}>
      <h2>{edit.kind === 'assistant' ? (edit.id ? 'Edit custom agent' : 'Create a custom agent') :
        (edit.id ? 'Edit character' : 'Create a character')}</h2>
      <label htmlFor="character-name">Name</label>
      <input id="character-name" value={edit.name} onChange={event => change('name', event.target.value)} required maxLength={70} autoFocus />
      <label htmlFor="character-description">Short description <small>Optional</small></label>
      <input id="character-description" value={edit.description || ''} onChange={event => change('description', event.target.value)}
        placeholder="A curious lighthouse keeper with stories to tell" maxLength={180} />
      <label htmlFor="character-persona">Personality and background</label>
      <textarea id="character-persona" value={edit.prompt} onChange={event => change('prompt', event.target.value)} required maxLength={5000}
        placeholder="Describe how they speak, what they know, and how they act." />
      {edit.kind === 'character' && <fieldset className="avatar-fields character-traits">
        <legend>Character details <small>Optional</small></legend>
        <label htmlFor="character-gender">Gender</label>
        <select id="character-gender" value={edit.gender || ''} onChange={event => change('gender', event.target.value)}>
          <option value="">Unspecified</option><option>Woman</option><option>Man</option><option>Nonbinary</option>
          <option>Genderfluid</option><option>Agender</option><option>Other</option>
        </select>
        <label htmlFor="character-age">Age in years</label>
        <input id="character-age" type="number" min="0" max="9999" value={edit.age ?? ''}
          onChange={event => change('age', event.target.value === '' ? null : Number(event.target.value))} />
        <label htmlFor="character-pronouns">Pronouns</label>
        <input id="character-pronouns" value={edit.pronouns || ''} maxLength={40} onChange={event => change('pronouns', event.target.value)} />
        <label htmlFor="character-background">Background</label>
        <textarea id="character-background" value={edit.background || ''} maxLength={1600} onChange={event => change('background', event.target.value)} />
        <label htmlFor="character-speaking-style">Speaking style</label>
        <textarea id="character-speaking-style" value={edit.speakingStyle || ''} maxLength={500}
          onChange={event => change('speakingStyle', event.target.value)} />
      </fieldset>}
      <fieldset className="avatar-fields">
        <legend>Profile picture</legend>
        <div className="inline-actions">
          {edit.image ? <span className="character-badge"><img src={edit.image} alt="Photo preview" /></span> :
            edit.avatarAction !== 'remove' && <CharacterBadge character={edit} />}
          <button className="soft" type="button" onClick={() => act(async () => {
            const upload = await call('avatar.pick');
            if (upload) setEdit(value => ({ ...value, avatarAction: 'upload', upload: upload.key, image: upload.image, avatarUrl: '' }));
          })}>Upload from this PC</button>
          {(edit.avatarKey || edit.image || edit.avatarUrl) && <button type="button" className="soft" onClick={() =>
            setEdit(value => ({ ...value, avatarAction: 'remove', upload: '', image: '', avatarUrl: '' }))}>Remove photo</button>}
        </div>
        <label htmlFor="avatar-link">Or link to a public HTTPS image</label>
        <input id="avatar-link" type="url" placeholder="https://example.com/avatar.png" value={edit.avatarUrl || ''}
          onChange={event => {
            const avatarUrl = event.target.value;
            setEdit(value => ({ ...value, avatarUrl, image: '', avatarAction: avatarUrl ? 'link' : 'remove' }));
          }} />
        <small>Linked pictures refresh when shown. HereSprint keeps an encrypted copy for offline use.</small>
      </fieldset>
      {edit.kind === 'character' && <><label htmlFor="character-greeting">First message <small>Optional</small></label>
      <textarea id="character-greeting" value={edit.greeting || ''} onChange={event => change('greeting', event.target.value)} maxLength={1600}
        placeholder="A greeting the character sends when a conversation starts." />
      <label className="control-label"><input type="checkbox" checked={edit.recallChats !== false}
        onChange={event => change('recallChats', event.target.checked)} /> Save and recall memory from this character's chats</label></>}
      <div className="inline-actions"><button className="primary" disabled={!edit.name.trim() || !edit.prompt.trim()}>Save {edit.kind === 'assistant' ? 'agent' : 'character'}</button>
        <button className="soft" type="button" onClick={() => setEdit(null)}>Cancel</button></div>
    </form> : !characters.length ? <Empty icon={UserCircle} title="Your characters will appear here"
      text="Create one to start a chat and carry details into future conversations." /> :
      <div className="character-grid">{characters.map(item => <article className="panel character-card" key={item.id}>
        <div className="character-card-heading">
          <CharacterBadge character={item} /><div><h2>{item.name}</h2>
            <small>{item.recallChats === false ? 'Saved notes only' : 'Remembers past chats'}</small></div>
          <Tool icon={PencilSimple} label={'Edit ' + item.name} onClick={() => setEdit(item)} />
          <Tool icon={Trash} label={'Delete ' + item.name} onClick={() => confirm('Delete ' + item.name + '?',
            'Their saved memory notes will be deleted. Your previous conversations stay on this PC.',
            async () => update(await call('preset.delete', { id: item.id })), 'Delete character')} />
        </div>
        {item.description && <p>{item.description}</p>}
        <div className="inline-actions">
          <button className="primary" onClick={() => act(() => open(item.id))}><ChatCircleDots size={18} /> Start chat</button>
          <button className="soft" onClick={() => focus(item.id)}><BookmarkSimple size={17} /> Memory</button>
        </div>
      </article>)}</div>}
    {!edit && agents.length > 0 && <section className="custom-agents">
      <h2>Custom agents</h2>
      <div className="character-grid">{agents.map(item => <article className="panel character-card" key={item.id}>
        <div className="character-card-heading"><CharacterBadge character={item} /><div><h2>{item.name}</h2>
          {item.description && <small>{item.description}</small>}</div>
          <Tool icon={PencilSimple} label={'Edit ' + item.name} onClick={() => setEdit(item)} />
          <Tool icon={Trash} label={'Delete ' + item.name} onClick={() => confirm('Delete ' + item.name + '?',
            'Previous conversations stay on this PC.', async () => update(await call('preset.delete', { id: item.id })), 'Delete agent')} />
        </div>
        <button className="soft" onClick={() => openAgent(item.id)}>Open in Agent <ArrowRight size={16} /></button>
      </article>)}</div>
    </section>}
    {!edit && <section className="panel character-rules">
      <div className="section-label"><h2>Global character rules</h2><button className="soft" type="button"
        aria-expanded={rulesOpen} onClick={() => {
          if (rulesOpen) { setRulesOpen(false); return; }
          act(async () => {
            setRules(await call('character.rules'));
            setRulesMessage('');
            setRulesOpen(true);
          });
        }}>{rulesOpen ? 'Close rules' : 'Edit rules'}</button></div>
      <p className="subtle">These rules apply to every character and take precedence over conflicting profile details.</p>
      {rulesOpen && <form className="form-stack" onSubmit={event => {
        event.preventDefault();
        act(async () => {
          setRules(await call('character.rules.save', { text: rules }));
          setRulesMessage('Rules saved.');
        });
      }}>
        <label htmlFor="character-global-rules">Rules for all characters</label>
        <textarea id="character-global-rules" maxLength={4000} value={rules} onChange={event => {
          setRules(event.target.value);
          setRulesMessage('');
        }} />
        <div className="inline-actions"><button type="submit" className="primary">Save rules</button>
          <span className="subtle" role="status">{rulesMessage}</span></div>
      </form>}
    </section>}
  </div></Transition>;
}

function CharacterMemory({ character, open, close, edit, act, confirm }) {
  const [notes, setNotes] = useState(null);
  const [value, setValue] = useState('');
  const [checkpoints, setCheckpoints] = useState([]);
  useEffect(() => {
    let current = true;
    act(async () => {
      const [list, saved] = await Promise.all([
        call('character.memory', { profile: character.id }), call('character.checkpoints', { profile: character.id })
      ]);
      if (current) { setNotes(list); setCheckpoints(saved); }
    });
    return () => { current = false; };
  }, [character.id, act]);

  return <Transition className="page-scroll"><div className="content">
    <button className="text-btn back-link" onClick={close}><ArrowLeft size={16} /> All characters</button>
    <Heading title={character.name} text={character.description || 'Character profile'}
      actions={<button className="primary" onClick={() => act(() => open(character.id))}>Start chat <ArrowRight size={16} /></button>} />
    <div className="panel character-summary">
      <CharacterBadge character={character} />
      <div><h2>Character memory</h2><p className="subtle">{character.recallChats === false
        ? 'New chats can recall saved notes for this character.'
        : 'New chats can recall saved notes and relevant details from this character’s past conversations.'}</p></div>
      <Tool icon={PencilSimple} label="Edit character" onClick={edit} />
    </div>
    <form className="panel form-stack" onSubmit={event => {
      event.preventDefault();
      act(async () => {
        setNotes(await call('character.remember', { profile: character.id, text: value }));
        setValue('');
      });
    }}>
      <label htmlFor="character-note">Add a memory for {character.name}</label>
      <textarea id="character-note" placeholder="A detail, preference, or event you want them to remember"
        value={value} onChange={event => setValue(event.target.value)} maxLength={1600} />
      <button className="primary" disabled={!value.trim()}><Plus size={17} /> Save memory</button>
    </form>
    {checkpoints.length > 0 && <section className="panel automatic-memories">
      <h2>Automatically saved conversations</h2>
      {checkpoints.map(item => <details key={item.through}>
        <summary>Three exchanges{item.facts.length ? ' · ' + item.facts.length + ' saved details' : ''}</summary>
        {item.facts.length > 0 && <ul>{item.facts.map(fact => <li key={fact}>{fact}</li>)}</ul>}
        {item.excerpts.map(turn => <p key={turn.id}><strong>{turn.role === 'user' ? 'You' : character.name}</strong> {turn.text}</p>)}
      </details>)}
    </section>}
    {notes === null ? <div className="blank-row"><Spin /> Loading memory…</div> :
      notes.length === 0 ? <Empty icon={Note} title="No saved notes" text="Add a memory here or save a message from this character’s chat." /> :
      <div className="notes">{notes.map(note => <div className="note-row" key={note.id}><p>{note.text}</p>
        <Tool icon={Trash} label="Delete character memory" onClick={() => confirm('Delete this memory?',
          'This character will no longer use this saved note.',
          async () => setNotes(await call('character.forget', { profile: character.id, id: note.id })), 'Delete memory')} />
      </div>)}</div>}
  </div></Transition>;
}
