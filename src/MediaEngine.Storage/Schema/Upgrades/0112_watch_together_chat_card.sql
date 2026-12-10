-- Watch Together version 5 (spec watch-together-v5 D34 and D36). chat_card_agreed: the profile has agreed to the chat first-use card, kept once per
-- profile so it follows the person to every device (one yes or no, never any chat). approved_with_tuvima_id and paired_with_tuvima_id: the person who
-- approved an app's pairing was signed in with Tuvima ID, so that app may be offered chat. Pre-release: nothing is converted; existing rows read as no.
ALTER TABLE profile_watch_together_settings ADD COLUMN chat_card_agreed INTEGER NOT NULL DEFAULT 0 CHECK (chat_card_agreed IN (0, 1));
ALTER TABLE device_pairing_requests ADD COLUMN approved_with_tuvima_id INTEGER NOT NULL DEFAULT 0 CHECK (approved_with_tuvima_id IN (0, 1));
ALTER TABLE client_devices ADD COLUMN paired_with_tuvima_id INTEGER NOT NULL DEFAULT 0 CHECK (paired_with_tuvima_id IN (0, 1));
