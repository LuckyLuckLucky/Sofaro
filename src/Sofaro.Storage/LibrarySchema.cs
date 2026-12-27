namespace Sofaro.Storage;

// One step per version. A step that was released never changes; a new version gets a new step.
internal static class LibrarySchema
{
    internal static readonly string[] Steps =
    [
        """
        CREATE TABLE game (
            id TEXT PRIMARY KEY NOT NULL CHECK (id <> ''),
            title TEXT NOT NULL,
            genre TEXT,
            user_title TEXT,
            hidden INTEGER NOT NULL CHECK (hidden IN (0, 1)),
            user_installation TEXT REFERENCES installation (id),
            added TEXT NOT NULL
        ) STRICT;

        -- old_id was joined into game_id. Nothing else changes, so removing the row undoes it.
        CREATE TABLE game_alias (
            old_id TEXT PRIMARY KEY NOT NULL REFERENCES game (id),
            game_id TEXT NOT NULL REFERENCES game (id),
            CHECK (old_id <> game_id)
        ) STRICT;

        CREATE TABLE store_entry (
            store TEXT NOT NULL,
            store_id TEXT NOT NULL,
            game_id TEXT NOT NULL REFERENCES game (id),
            PRIMARY KEY (store, store_id)
        ) STRICT;

        CREATE TABLE installation (
            id TEXT PRIMARY KEY NOT NULL CHECK (id <> ''),
            game_id TEXT NOT NULL REFERENCES game (id),
            source TEXT NOT NULL,
            source_key TEXT NOT NULL,
            title TEXT NOT NULL,
            folder TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('ready', 'partial', 'missing', 'offline')),
            last_seen TEXT NOT NULL,
            console TEXT,
            mark TEXT,
            user_console TEXT,
            hidden INTEGER NOT NULL CHECK (hidden IN (0, 1)),
            UNIQUE (source, source_key)
        ) STRICT;

        CREATE TABLE launch_method (
            installation_id TEXT NOT NULL REFERENCES installation (id),
            origin TEXT NOT NULL CHECK (origin IN ('import', 'user')),
            program TEXT NOT NULL,
            arguments TEXT NOT NULL,
            process_name TEXT,
            exclude TEXT,
            via_launcher INTEGER NOT NULL CHECK (via_launcher IN (0, 1)),
            PRIMARY KEY (installation_id, origin)
        ) STRICT;

        CREATE TABLE scan_folder (
            path TEXT PRIMARY KEY NOT NULL,
            console TEXT,
            added TEXT NOT NULL
        ) STRICT;
        """,
        """
        -- A file of an older Sofaro that was taken over. That happens once: afterwards the library is the only truth.
        CREATE TABLE taken_over (
            source TEXT PRIMARY KEY NOT NULL
        ) STRICT;
        INSERT INTO taken_over SELECT 'file' WHERE EXISTS (SELECT 1 FROM installation WHERE source = 'file');

        -- The entry of that file whose game was found at this place.
        ALTER TABLE installation ADD COLUMN stands_for TEXT REFERENCES installation (id);
        """,
        """
        -- What an earlier launcher knew, one row per game there. Also with 0 seconds it says that the game was taken over.
        -- last_played is Unix time in milliseconds: a coarser value would look like a change at the next import.
        CREATE TABLE prior_play (
            prior_id TEXT PRIMARY KEY NOT NULL CHECK (prior_id <> ''),
            game_id TEXT NOT NULL REFERENCES game (id),
            seconds INTEGER NOT NULL CHECK (seconds >= 0),
            last_played INTEGER
        ) STRICT;

        CREATE TABLE list_entry (
            list TEXT NOT NULL CHECK (list <> ''),
            game_id TEXT NOT NULL REFERENCES game (id),
            PRIMARY KEY (list, game_id)
        ) STRICT;

        -- Entries whose game is not here yet, whole and as JSON, because only the import reads them.
        CREATE TABLE prior_waiting (
            prior_id TEXT PRIMARY KEY NOT NULL CHECK (prior_id <> ''),
            entry TEXT NOT NULL
        ) STRICT;

        -- The player said that they are not the same game.
        CREATE TABLE prior_refused (
            prior_id TEXT NOT NULL CHECK (prior_id <> ''),
            game_id TEXT NOT NULL REFERENCES game (id),
            PRIMARY KEY (prior_id, game_id)
        ) STRICT;
        """,
        """
        -- Which game of a database the player said it is. No entry: none of those that were shown, and refused holds them as JSON.
        -- title is the name over there, asked the title the game had when the player answered, console where it stood then.
        CREATE TABLE database_choice (
            game_id TEXT NOT NULL REFERENCES game (id),
            source TEXT NOT NULL CHECK (source <> ''),
            entry TEXT CHECK (entry <> ''),
            title TEXT,
            asked TEXT NOT NULL,
            refused TEXT NOT NULL,
            day TEXT NOT NULL,
            console TEXT,
            PRIMARY KEY (game_id, source)
        ) STRICT;
        """,
        """
        -- The player said that these two places are not the same game. Each is named by its source and key, paths in capitals, because an
        -- installation can get a new row. Every pair stands here once, in the order that ApartPair.Of gives it.
        CREATE TABLE apart (
            source TEXT NOT NULL CHECK (source <> ''),
            source_key TEXT NOT NULL,
            other_source TEXT NOT NULL CHECK (other_source <> ''),
            other_key TEXT NOT NULL,
            PRIMARY KEY (source, source_key, other_source, other_key),
            CHECK (source <> other_source OR source_key <> other_key)
        ) STRICT;
        """,
        """
        -- What the player set for one game: a name that Sofaro knows and its value as text. A new option needs no new format, and one that
        -- an older Sofaro does not know is left alone.
        CREATE TABLE game_option (
            game_id TEXT NOT NULL REFERENCES game (id),
            name TEXT NOT NULL CHECK (name <> ''),
            value TEXT NOT NULL CHECK (value <> ''),
            PRIMARY KEY (game_id, name)
        ) STRICT;
        """
    ];
}
