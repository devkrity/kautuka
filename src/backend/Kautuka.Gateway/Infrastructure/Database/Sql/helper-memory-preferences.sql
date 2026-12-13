CREATE TABLE helper_memory_preferences (
    owner_user_id TEXT NOT NULL REFERENCES runtime_users(user_id) ON DELETE CASCADE,
    agent_id TEXT NOT NULL REFERENCES agents(id) ON DELETE CASCADE,
    use_personal INTEGER NOT NULL DEFAULT 1 CHECK (use_personal IN (0,1)),
    share INTEGER NOT NULL DEFAULT 0 CHECK (share IN (0,1)),
    consume INTEGER NOT NULL DEFAULT 0 CHECK (consume IN (0,1)),
    PRIMARY KEY (owner_user_id,agent_id)
);
