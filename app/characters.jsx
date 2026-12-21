import { useEffect, useState } from 'react';
import { ArrowLeft, ArrowRight, BookmarkSimple, ChatCircleDots, Note, PencilSimple, Plus, Trash, UserCircle } from '@phosphor-icons/react';
import { call } from './native';
import { Empty, Heading, Spin, Tool, Transition } from './ui';

const blank = { id: '', name: '', description: '', prompt: '', greeting: '', kind: 'character', recallChats: true };

export function CharacterBadge({ character, className = '' }) {
  return <span aria-hidden="true" className={'character-badge ' + className}>
    {Array.from(character.name.trim()).slice(0, 1).join('').toLocaleUpperCase() || <UserCircle size={20} />}
  </span>;
}

export function Characters({ characters, focused, focus, act, open, update, confirm }) {
  const [edit, setEdit] = useState(null);
  const character = characters.find(item => item.id === focused);
  const change = (key, value) => setEdit(item => ({ ...item, [key]: value }));

  if (character && !edit) return <CharacterMemory key={character.id} character={character} open={open}
    close={() => focus('')} edit={() => setEdit(character)} act={act} confirm={confirm} />;

  function save(event) {
    event.preventDefault();
    act(async () => {
      const presets = await call('preset.save', edit);
      update(presets);
      const saved = edit.id ? presets.find(item => item.id === edit.id) :
        presets.find(item => item.kind === 'character' && !characters.some(existing => existing.id === item.id));
      setEdit(null);
      if (saved) focus(saved.id);
    });
  }

  return <Transition className="page-scroll"><div className="content">
    <Heading title="Characters" text="Give a character a name, a personality, and their own memory."
      actions={!edit && <button className="primary" onClick={() => setEdit(blank)}><Plus size={18} /> New character</button>} />
    {edit ? <form className="panel form-stack character-editor" onSubmit={save}>
      <h2>{edit.id ? 'Edit character' : 'Create a character'}</h2>
      <label htmlFor="character-name">Name</label>
      <input id="character-name" value={edit.name} onChange={event => change('name', event.target.value)} required maxLength={70} autoFocus />
      <label htmlFor="character-description">Short description <small>Optional</small></label>
      <input id="character-description" value={edit.description || ''} onChange={event => change('description', event.target.value)}
        placeholder="A curious lighthouse keeper with stories to tell" maxLength={180} />
      <label htmlFor="character-persona">Personality and background</label>
      <textarea id="character-persona" value={edit.prompt} onChange={event => change('prompt', event.target.value)} required maxLength={5000}
        placeholder="Describe how they speak, what they know, and how they act." />
      <label htmlFor="character-greeting">First message <small>Optional</small></label>
      <textarea id="character-greeting" value={edit.greeting || ''} onChange={event => change('greeting', event.target.value)} maxLength={1600}
        placeholder="A greeting the character sends when a conversation starts." />
      <label className="control-label"><input type="checkbox" checked={edit.recallChats !== false}
        onChange={event => change('recallChats', event.target.checked)} /> Recall this character's past chats</label>
      <div className="inline-actions"><button className="primary" disabled={!edit.name.trim() || !edit.prompt.trim()}>Save character</button>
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
  </div></Transition>;
}

function CharacterMemory({ character, open, close, edit, act, confirm }) {
  const [notes, setNotes] = useState(null);
  const [value, setValue] = useState('');
  useEffect(() => {
    let current = true;
    act(async () => {
      const list = await call('character.memory', { profile: character.id });
      if (current) setNotes(list);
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
    {notes === null ? <div className="blank-row"><Spin /> Loading memory…</div> :
      notes.length === 0 ? <Empty icon={Note} title="No saved notes" text="Add a memory here or save a message from this character’s chat." /> :
      <div className="notes">{notes.map(note => <div className="note-row" key={note.id}><p>{note.text}</p>
        <Tool icon={Trash} label="Delete character memory" onClick={() => confirm('Delete this memory?',
          'This character will no longer use this saved note.',
          async () => setNotes(await call('character.forget', { profile: character.id, id: note.id })), 'Delete memory')} />
      </div>)}</div>}
  </div></Transition>;
}
