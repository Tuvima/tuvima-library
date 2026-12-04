-- Reset by email is gone (spec sign-in-without-email, packet NE2): one-time reset links were the only thing stored in this table, and
-- recovery codes, an administrator reset in the Dashboard and the server command replace them. Pre-release: nothing is carried across.
-- Dropping a table drops its own indexes.
DROP TABLE password_reset_challenges;
