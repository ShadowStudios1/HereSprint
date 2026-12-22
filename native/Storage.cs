using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace HereSprint;

internal sealed class Storage
{
    private readonly string _connection;
    private readonly string _password;
    public string Root { get; }
    public string Models { get; }
    public Preferences Prefs => Get<Preferences>("prefs") ?? new();

    public Storage(string root)
    {
        Root = root;
        Models = Path.Combine(root, "models");
        Directory.CreateDirectory(Models);
        _password = AppLock.ForRoot(root)?.DatabasePassword ?? "";
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "heresprint.db"), Password = _password,
            Pooling = _password.Length == 0 }.ToString();
        using var connection = Open();
        Exec(connection, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS models (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS jobs (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS chats (id TEXT PRIMARY KEY, title TEXT NOT NULL, model TEXT, profile TEXT, updated INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS messages (id INTEGER PRIMARY KEY, chat TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE, role TEXT NOT NULL, text TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS messages_chat ON messages(chat,id);
            CREATE TABLE IF NOT EXISTS presets (id TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS memories (id INTEGER PRIMARY KEY, text TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS memory_search USING fts5(text, content='memories', content_rowid='id');
            CREATE TRIGGER IF NOT EXISTS memory_insert AFTER INSERT ON memories BEGIN
                INSERT INTO memory_search(rowid,text) VALUES(new.id,new.text);
            END;
            CREATE TRIGGER IF NOT EXISTS memory_delete AFTER DELETE ON memories BEGIN
                INSERT INTO memory_search(memory_search,rowid,text) VALUES('delete',old.id,old.text);
            END;
            """);
        UpgradeCharacterMemory(connection);
    }

    private static void UpgradeCharacterMemory(SqliteConnection db)
    {
        using var transaction = db.BeginTransaction();
        using var version = Command(db, "PRAGMA user_version");
        version.Transaction = transaction;
        int schema = Convert.ToInt32(version.ExecuteScalar());
        if (schema < 2)
        {
            using var migration = Command(db, """
                CREATE INDEX IF NOT EXISTS chats_profile ON chats(profile,updated);
                CREATE TABLE IF NOT EXISTS character_notes (
                    id INTEGER PRIMARY KEY,
                    profile TEXT NOT NULL REFERENCES presets(id) ON DELETE CASCADE,
                    text TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS character_notes_profile ON character_notes(profile,id);
                CREATE VIRTUAL TABLE IF NOT EXISTS character_chat_search USING fts5(text, content='messages', content_rowid='id');
                INSERT INTO character_chat_search(character_chat_search) VALUES('rebuild');
                CREATE TRIGGER IF NOT EXISTS character_message_insert AFTER INSERT ON messages BEGIN
                    INSERT INTO character_chat_search(rowid,text) VALUES(new.id,new.text);
                END;
                CREATE TRIGGER IF NOT EXISTS character_message_delete AFTER DELETE ON messages BEGIN
                    INSERT INTO character_chat_search(character_chat_search,rowid,text) VALUES('delete',old.id,old.text);
                END;
                PRAGMA user_version=2;
                """);
            migration.Transaction = transaction;
            migration.ExecuteNonQuery();
        }
        if (schema < 3)
        {
            using var stats = Command(db, "ALTER TABLE messages ADD COLUMN stats TEXT; PRAGMA user_version=3;");
            stats.Transaction = transaction;
            stats.ExecuteNonQuery();
        }
        if (schema < 4)
        {
            using var agent = Command(db, """
                ALTER TABLE chats ADD COLUMN workspace TEXT;
                ALTER TABLE messages ADD COLUMN agent TEXT;
                PRAGMA user_version=4;
                """);
            agent.Transaction = transaction;
            agent.ExecuteNonQuery();
        }
        if (schema < 5)
        {
            using var reasoning = Command(db, "ALTER TABLE messages ADD COLUMN reasoning TEXT; PRAGMA user_version=5;");
            reasoning.Transaction = transaction;
            reasoning.ExecuteNonQuery();
        }
        if (schema < 6)
        {
            using var memory = Command(db, """
                CREATE TABLE character_checkpoints (
                    profile TEXT NOT NULL REFERENCES presets(id) ON DELETE CASCADE,
                    chat TEXT NOT NULL REFERENCES chats(id) ON DELETE CASCADE,
                    through INTEGER NOT NULL,
                    value TEXT NOT NULL,
                    PRIMARY KEY(chat,through)
                );
                CREATE INDEX character_checkpoints_profile ON character_checkpoints(profile,through);
                PRAGMA user_version=6;
                """);
            memory.Transaction = transaction;
            memory.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"$p{i}", values[i] ?? DBNull.Value);
        return command;
    }

    private static int Exec(SqliteConnection db, string sql, params object?[] values)
    {
        using var command = Command(db, sql, values);
        return command.ExecuteNonQuery();
    }

    private T[] Read<T>(string sql, Func<SqliteDataReader, T> map, params object?[] values)
    {
        using var db = Open();
        using var command = Command(db, sql, values);
        using var rows = command.ExecuteReader();
        var result = new List<T>();
        while (rows.Read()) result.Add(map(rows));
        return [.. result];
    }

    private void Write(string sql, params object?[] values)
    {
        using var db = Open();
        Exec(db, sql, values);
    }

    public T? Get<T>(string key) => ReadValue<T>("kv", "key", key);
    public void Put<T>(string key, T value) => Save("kv", "key", key, value);
    public ModelFile[] Inventory() => ReadValues<ModelFile>("models");
    public ModelFile? Model(string id) => ReadValue<ModelFile>("models", "id", id);
    public void SaveModel(ModelFile model) => Save("models", "id", model.Id, model);
    public void ForgetModel(string id) => Write("DELETE FROM models WHERE id=$p0", id);
    public Job[] Jobs() => ReadValues<Job>("jobs");
    public void SaveJob(Job job) => Save("jobs", "id", job.Id, job);
    public void ForgetJob(string id) => Write("DELETE FROM jobs WHERE id=$p0", id);
    public Preset[] Presets() => ReadValues<Preset>("presets");
    public Preset? Preset(string id) => ReadValue<Preset>("presets", "id", id);
    public void SavePreset(Preset preset) => Save("presets", "id", preset.Id, preset);
    public void ForgetPreset(string id) => Write("DELETE FROM presets WHERE id=$p0", id);

    private T[] ReadValues<T>(string table) => Read($"SELECT value FROM {table} ORDER BY rowid DESC",
        row => JsonSerializer.Deserialize<T>(row.GetString(0), Json.Web)!);

    private T? ReadValue<T>(string table, string column, string key) =>
        Read($"SELECT value FROM {table} WHERE {column}=$p0", row => JsonSerializer.Deserialize<T>(row.GetString(0), Json.Web), key)
            .FirstOrDefault();

    private void Save<T>(string table, string column, string key, T value) =>
        Write($"INSERT INTO {table}({column},value) VALUES($p0,$p1) ON CONFLICT({column}) DO UPDATE SET value=excluded.value",
            key, JsonSerializer.Serialize(value, Json.Web));

    private static Chat ChatRow(SqliteDataReader row) => new(row.GetString(0), row.GetString(1),
        row.IsDBNull(2) ? null : row.GetString(2), row.IsDBNull(3) ? null : row.GetString(3), row.GetInt64(4),
        row.IsDBNull(5) ? null : row.GetString(5));

    public Chat[] Chats() => Read("SELECT id,title,model,profile,updated,workspace FROM chats ORDER BY updated DESC", ChatRow);
    public Chat? Chat(string id) => Read("SELECT id,title,model,profile,updated,workspace FROM chats WHERE id=$p0", ChatRow, id).FirstOrDefault();
    public Chat Create(string? profile = null)
    {
        var preset = profile is null ? null : Preset(profile) ?? throw new UserError("That profile is no longer available.");
        var chat = new Chat(Guid.NewGuid().ToString("N"), preset?.Kind == "character" ? $"Chat with {preset.Name}" : "New chat",
            null, profile, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO chats(id,title,model,profile,updated) VALUES($p0,$p1,$p2,$p3,$p4);
            INSERT INTO messages(chat,role,text) SELECT $p0,'assistant',$p5 WHERE length($p5)>0;
            """, chat.Id, chat.Title, chat.Model, chat.Profile, chat.Updated,
            preset is { Kind: "character", Greeting.Length: > 0 } ? preset.Greeting : "");
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
        return chat;
    }
    public void Rename(string id, string title) => Write("UPDATE chats SET title=$p1 WHERE id=$p0", id, title);
    public void DeleteChat(string id) => Write("DELETE FROM chats WHERE id=$p0", id);

    public Turn[] History(string chat) => Read("SELECT id,role,text,stats,reasoning FROM messages WHERE chat=$p0 ORDER BY id",
        row => new Turn(row.GetInt64(0), row.GetString(1), row.GetString(2),
            row.IsDBNull(3) ? null : JsonSerializer.Deserialize<ReplyStats>(row.GetString(3), Json.Web),
            row.IsDBNull(4) ? null : row.GetString(4)), chat);

    public void Commit(string chat, string model, string user, string reply, ReplyStats? stats = null, string? reasoning = null,
        string? rememberCharacter = null)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO messages(chat,role,text,stats,reasoning) VALUES($p0,'user',$p1,NULL,NULL),($p0,'assistant',$p2,$p6,$p7);
            UPDATE chats SET model=$p3,updated=$p4,title=CASE WHEN title='New chat' THEN $p5 ELSE title END WHERE id=$p0;
            """, chat, user, reply, model, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            string.Join(' ', user.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(9)),
            stats is null ? null : JsonSerializer.Serialize(stats, Json.Web), reasoning);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        if (rememberCharacter is not null) SaveCheckpoint(db, transaction, rememberCharacter, chat);
        transaction.Commit();
    }

    private static void SaveCheckpoint(SqliteConnection db, SqliteTransaction transaction, string profile, string chat)
    {
        using var recent = Command(db, """
            SELECT id,role,text FROM messages WHERE chat=$p0 AND
            id > COALESCE((SELECT max(through) FROM character_checkpoints WHERE chat=$p0),0)
            ORDER BY id DESC LIMIT 6;
            """, chat);
        recent.Transaction = transaction;
        var turns = new List<Turn>();
        using (var rows = recent.ExecuteReader())
            while (rows.Read()) turns.Add(new Turn(rows.GetInt64(0), rows.GetString(1), rows.GetString(2)));
        if (turns.Count(turn => turn.Role == "user") < 3) return;
        var checkpoint = CharacterContext.Checkpoint(chat, turns[0].Id, turns.AsEnumerable().Reverse());
        using var write = Command(db, """
            INSERT INTO character_checkpoints(profile,chat,through,value)
                SELECT $p0,$p1,$p2,$p3 WHERE EXISTS(SELECT 1 FROM chats c JOIN presets p ON p.id=c.profile WHERE c.id=$p1 AND p.id=$p0);
            """, profile, chat, checkpoint.Through, JsonSerializer.Serialize(checkpoint, Json.Web));
        write.Transaction = transaction;
        write.ExecuteNonQuery();
    }

    public void ContinueReply(string chat, Turn previous, string extra, ReplyStats stats, string? extraReasoning = null,
        string? retainedPrefix = null)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, """
            UPDATE messages SET text=$p3,stats=$p4,reasoning=$p5
            WHERE chat=$p0 AND id=$p1 AND role='assistant' AND text=$p2
                AND id=(SELECT MAX(id) FROM messages WHERE chat=$p0);
            """, chat, previous.Id, previous.Text, (retainedPrefix ?? previous.Text) + extra, JsonSerializer.Serialize(stats, Json.Web),
            extraReasoning is null ? previous.Reasoning :
                string.IsNullOrEmpty(previous.Reasoning) ? extraReasoning : previous.Reasoning + "\n\n" + extraReasoning);
        command.Transaction = transaction;
        if (command.ExecuteNonQuery() != 1) throw new UserError("This reply has changed. Reopen the conversation and try again.");
        using var touch = Command(db, "UPDATE chats SET updated=$p1 WHERE id=$p0", chat, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        touch.Transaction = transaction;
        touch.ExecuteNonQuery();
        transaction.Commit();
    }

    public Chat CommitAgent(Chat? existing, string workspace, string model, AgentTurn turn, string? profile = null)
    {
        var chat = existing ?? new Chat(Guid.NewGuid().ToString("N"),
            string.Join(' ', turn.Prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(9)),
            model, profile, 0, workspace);
        chat = chat with { Model = model, Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO chats(id,title,model,updated,workspace,profile) VALUES($p0,$p1,$p2,$p3,$p4,$p8)
            ON CONFLICT(id) DO UPDATE SET model=excluded.model,updated=excluded.updated;
            INSERT INTO messages(chat,role,text,agent) VALUES($p0,'user',$p5,NULL),($p0,'assistant',$p6,$p7);
            """, chat.Id, chat.Title, model, chat.Updated, workspace, turn.Prompt,
            string.Join("\n\n", new[] { turn.Answer, turn.Error, turn.Stopped ? "Task stopped." : "",
                turn.SavedFiles.Length > 0 ? "Saved files: " + string.Join(", ", turn.SavedFiles) : "" }.Where(text => text.Length > 0)),
            JsonSerializer.Serialize(turn, Json.Web), chat.Profile);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
        return chat;
    }

    public AgentTurn[] AgentHistory(string id) => Read(
        "SELECT agent FROM messages WHERE chat=$p0 AND agent IS NOT NULL ORDER BY id",
        row => JsonSerializer.Deserialize<AgentTurn>(row.GetString(0), Json.Web)!, id);

    public Chat Branch(string source, long until)
    {
        var original = Chat(source) ?? throw new UserError("That conversation is missing.");
        if (original.Workspace is not null) throw new UserError("Start a new Agent chat to work on a separate task.");
        var result = original with { Id = Guid.NewGuid().ToString("N"), Title = original.Title + " (branch)",
            Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO chats(id,title,model,profile,updated) VALUES($p0,$p1,$p2,$p3,$p4);
            INSERT INTO messages(chat,role,text,stats,reasoning)
                SELECT $p0,role,text,stats,reasoning FROM messages WHERE chat=$p5 AND id<=$p6 ORDER BY id;
            """, result.Id, result.Title, result.Model, result.Profile, result.Updated, source, until);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        transaction.Commit();
        return result;
    }

    public object[] Memories() => Read<object>("SELECT id,text FROM memories ORDER BY id DESC",
        row => new { id = row.GetInt64(0), text = row.GetString(1) });
    public void Remember(string text) => Write("INSERT INTO memories(text) VALUES($p0)", text);
    public void Forget(long id) => Write("DELETE FROM memories WHERE id=$p0", id);
    private static string RecallQuery(string text)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{3,30}")
            .Select(match => match.Value).Where(word => word is not
                ("that" or "this" or "with" or "what" or "please" or "about" or "the" or "and" or "you" or "your" or "was" or "remember" or "tell" or "can" or "had" or "how"))
            .Distinct().Take(14).Select(word => $"\"{word}\"");
        return string.Join(" OR ", words);
    }

    public string[] Recall(string text)
    {
        var query = RecallQuery(text);
        if (query.Length == 0) return [];
        return Read("SELECT m.text FROM memory_search JOIN memories m ON m.id=memory_search.rowid WHERE memory_search MATCH $p0 ORDER BY bm25(memory_search) LIMIT 5",
            row => row.GetString(0), query);
    }

    public CharacterNote[] CharacterNotes(string profile) => Read(
        "SELECT id,text FROM character_notes WHERE profile=$p0 ORDER BY id DESC",
        row => new CharacterNote(row.GetInt64(0), row.GetString(1)), profile);

    public CharacterCheckpoint[] CharacterCheckpoints(string profile, string? exclude = null) => Read("""
        SELECT value FROM character_checkpoints WHERE profile=$p0 AND ($p1 IS NULL OR chat<>$p1)
        ORDER BY through DESC LIMIT 12
        """, row => JsonSerializer.Deserialize<CharacterCheckpoint>(row.GetString(0), Json.Web)!, profile, exclude);

    public void RememberCharacter(string profile, string text) =>
        Write("INSERT INTO character_notes(profile,text) SELECT $p0,$p1 WHERE NOT EXISTS(SELECT 1 FROM character_notes WHERE profile=$p0 AND text=$p1)",
            profile, text);

    public void ForgetCharacterNote(string profile, long id) =>
        Write("DELETE FROM character_notes WHERE profile=$p0 AND id=$p1", profile, id);

    public Turn[] RecallCharacterChats(string profile, string currentChat, string input)
    {
        var query = RecallQuery(input);
        var matches = query.Length == 0 ? [] : Read("""
            SELECT m.id,m.role,substr(m.text,1,460) FROM character_chat_search
            JOIN messages m ON m.id=character_chat_search.rowid JOIN chats c ON c.id=m.chat
            WHERE character_chat_search MATCH $p0 AND c.profile=$p1 AND c.id<>$p2
            ORDER BY bm25(character_chat_search) + CASE m.role WHEN 'user' THEN 0 ELSE 0.2 END,m.id DESC LIMIT 5
            """, MemoryTurn, query, profile, currentChat);
        var recent = Read("""
            SELECT m.id,m.role,substr(m.text,1,460) FROM chats c JOIN messages m ON m.chat=c.id
            WHERE c.profile=$p0 AND c.id<>$p1 AND m.role='user'
            ORDER BY m.id DESC LIMIT 3
            """, MemoryTurn, profile, currentChat);
        return matches.Concat(recent).DistinctBy(turn => (turn.Role, turn.Text)).Take(6).ToArray();
    }

    private static Turn MemoryTurn(SqliteDataReader row) => new(row.GetInt64(0), row.GetString(1), row.GetString(2));

    public void Backup(string target)
    {
        using var live = Open();
        using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Password = _password,
            Pooling = false }.ToString());
        copy.Open();
        if (_password.Length > 0) Exec(copy, "PRAGMA user_version=1");
        live.BackupDatabase(copy);
    }
}
