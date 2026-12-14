-- Tuvima ID covers a household and Library never sends an email to it (spec sign-in-without-email, packet NE3, D3). The email-match route is gone,
-- so the "this login's email link needs checking again" mark has nothing left to record. Pre-release: nothing is converted. The household rule
-- (one Tuvima ID link per household, the person who links picks which profile they are) is kept by the link code inside one write, not by the
-- structure, so no table or column is added.
ALTER TABLE tuvima_id_person_state DROP COLUMN email_check_needed_at;
