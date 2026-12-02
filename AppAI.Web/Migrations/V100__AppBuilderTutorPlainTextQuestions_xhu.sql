-- V100: AppBuilder Tutor: question cards show plain text only (found in the 2026-12-02 re-test).
-- The ask_user card does not render markdown, so **bold** and bullet markers appeared as literal characters.
-- The "V100 TUTOR PLAIN TEXT QUESTIONS" marker below is the idempotency guard; do not rename it.
-- The guard preserves any later administrator edits on re-run.

UPDATE dbo.AppAgentSkillSet
SET
    SystemPrompt = SystemPrompt + N'

V100 TUTOR PLAIN TEXT QUESTIONS
Question cards (ask_user) show plain text only. In the question text and in every option label:
- Do not use markdown symbols: no asterisks for bold or italics, no # headings, no backticks, no underscores for emphasis.
- Write a short summary as plain sentences or as lines starting with a dash and a space, for example: Goal: track leave requests.
- Quote screen labels in double quotation marks instead of bold, for example "Approve - Build it".
- Keep line breaks between the parts (What I heard, Why this matters, the question).
',
    Version = CASE WHEN Version < 100 THEN 100 ELSE Version END
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V100 TUTOR PLAIN TEXT QUESTIONS%';
GO
