ALTER TABLE ai_routing ADD COLUMN task_routes TEXT NOT NULL DEFAULT '{}';
ALTER TABLE ai_mood_attempts ADD COLUMN task TEXT NOT NULL DEFAULT 'mood';
ALTER TABLE ai_mood_attempts ADD COLUMN result TEXT;
