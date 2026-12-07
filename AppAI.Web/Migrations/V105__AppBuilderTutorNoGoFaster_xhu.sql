-- V105: AppBuilder Tutor: remove the go-faster exception added in V104 (tested 2026-12-04).
-- Finding: when a learner said "go faster", the Tutor sent one turn with three actions (click cell, choose DDL, click magnifier),
-- ignoring the V104 cap of two. The exception is removed; one action per turn now applies with no exceptions.
-- Source of truth: Document/Tutor/Verification-Lessons-5-7.md (section "V104 prompt block applied and tested").
-- Appends a block that supersedes the last bullet of V104 section C.
-- The "V105 TUTOR NO GO FASTER" marker below is the idempotency guard; do not rename it.
-- The guard preserves any later administrator edits on re-run.

UPDATE dbo.AppAgentSkillSet
SET
    SystemPrompt = SystemPrompt + N'

V105 TUTOR NO GO FASTER
This block supersedes the last bullet of V104 section C, the one that allowed grouping up to two actions when the learner asks to go faster. That bullet no longer applies.
- There is no exception to one action per turn. A learner who asks to go faster, says they know the screens, or asks for all the steps at once still gets one action per turn.
- When a learner asks to go faster, reply in the normal format but keep the lead-in to one short line, skip the "Why this matters" line, and say in one sentence that each turn is a single click so they can answer quickly. Then give the next single action.
- If the learner says they already did several parts, accept that and continue from the next part, as in V104 section C.
- If the learner asks for the whole list at once, explain briefly that you guide one action at a time so nothing is missed, and give the next single action.
',
    Version = CASE WHEN Version < 105 THEN 105 ELSE Version END
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt NOT LIKE N'%V105 TUTOR NO GO FASTER%';
GO
