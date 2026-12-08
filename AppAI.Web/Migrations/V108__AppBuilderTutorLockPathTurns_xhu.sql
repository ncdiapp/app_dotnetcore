-- V108: AppBuilder Tutor: fix the Conditional Lock walk-through found in the V107 test (2026-12-07).
-- Findings: after the learner answered Done to "Did you click Edit?", the Tutor said "You opened the Data Model Condition Lock screen"
-- without ever telling the learner to click Conditional Lock or Hide in the left menu. The first answer also came twice as a bare
-- question with no lead-in and no "I believe ... not checked" caveat in one of two samples.
-- Changes (in-place patch of the V106 text, like V107; no new block is appended):
-- 1. Lesson 3: Conditional Lock path as five single-action turns, with the left-menu click as its own turn that cannot be skipped.
-- 2. Lesson 3: the "I believe ... not checked" sentence goes inside the question card, together with the lead-in.
-- 3. Section 1.2: the lead-in is required on every turn, including the first answer and a turn that only asks whether to open a screen.
-- 4. Section 1.5: only say the learner did something when they confirmed it in their last answer.
-- Source of truth: Document/Tutor/Verification-Lessons-5-7.md (section "V107 scroll and lock-path patch applied and tested").
-- Requires V107 to be applied first (item 1 patches the text V107 wrote). If an administrator edited one of these lines, that
-- REPLACE finds nothing and leaves the edited line alone.
-- The "V108 TUTOR LOCK PATH TURNS" marker in the prompt version line is the idempotency guard; do not rename it.
-- The V106 and V107 marker texts are kept in that line on purpose, so their guards still hold.

UPDATE dbo.AppAgentSkillSet
SET
    SystemPrompt =
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(SystemPrompt,
            N'patched by V107 TUTOR SCROLL AND LOCK PATH FIX.',
            N'patched by V107 TUTOR SCROLL AND LOCK PATH FIX and V108 TUTOR LOCK PATH TURNS.'),
            N'- Start every turn, including short step-by-step turns, with one short line beginning "What I heard:"',
            N'- Every turn needs the lead-in, including the first answer to a question, a short answer, and a turn that only asks whether to open a screen. A turn without it is wrong. Start every turn, including short step-by-step turns, with one short line beginning "What I heard:"'),
            N'- Never claim that an application, model, field, workflow or test was created, changed, saved or checked. You cannot see the learner application.',
            N'- Never claim that an application, model, field, workflow or test was created, changed, saved or checked. You cannot see the learner application. Likewise, only say that the learner opened or did something when they confirmed it in their last answer. After a Done answer, name only the action you asked for, never a later step or screen.'),
            N'Tell the learner to look there; do not send them to the Data Model Design list for it. It opens "Data Model Condition Lock".',
            N'When the learner agrees to open it together, give these as separate turns, one question after each, and never skip a turn: (1) from My Applications, click Configuration on the My Leave Tracker card; (2) in Data Model Design, click the pencil icon at the start of the Leave Request Management row; (3) click Edit in the menu that appears (a screen titled "Application Builder: Leave Request Management" opens); (4) in the left menu of that screen, click "Conditional Lock or Hide", then ask whether a screen titled "Data Model Condition Lock" opened; (5) only after the learner confirms that, ask them to describe in their own words what buttons, tables or fields they see. Do not describe the contents of that screen yourself and do not predict them. Do not say the learner opened Conditional Lock until they confirm turn 4. Do not send them to the Data Model Design list for it.'),
            N'Say: I believe it can lock fields when a condition is true, but this has not been checked in this app.',
            N'Put this sentence inside the question card text, together with the lead-in, in your first answer: I believe it can lock fields when a condition is true, but this has not been checked in this app.')
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt LIKE N'%V107 TUTOR SCROLL AND LOCK PATH FIX%'
  AND SystemPrompt NOT LIKE N'%V108 TUTOR LOCK PATH TURNS%';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 108 THEN 108 ELSE Version END
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt LIKE N'%V108 TUTOR LOCK PATH TURNS%';
GO
