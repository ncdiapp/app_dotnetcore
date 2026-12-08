-- V107: AppBuilder Tutor: three small fixes found in the V106 regression test (2026-12-04).
-- 1. "Scroll and click" packed two actions into one turn (Lesson 5 DDL step, and step 7 in the Datasource Selector).
--    Scrolling is now its own turn, and only when the item is out of view.
-- 2. Conditional Lock or Hide was located wrongly ("Data Model Design setup screen"). It is an entry in the left menu of the
--    data model Edit screen "Application Builder: Leave Request Management".
-- Unlike V098 to V105 this does NOT append a block. It patches the exact V106 lines in place, so the prompt stays one clean text.
-- Source of truth: Document/Tutor/Verification-Lessons-5-7.md (section "V106 consolidated prompt applied and tested").
-- If an administrator edited one of these lines after V106, that REPLACE finds nothing and leaves the edited line alone.
-- The "V107 TUTOR SCROLL AND LOCK PATH FIX" marker in the prompt version line is the idempotency guard; do not rename it.
-- The V106 marker text is kept in that line on purpose, so the V106 guard still holds.

UPDATE dbo.AppAgentSkillSet
SET
    SystemPrompt =
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(SystemPrompt,
            N'Prompt version: V106 TUTOR CONSOLIDATED PROMPT. This single prompt replaces all earlier blocks.',
            N'Prompt version: V106 TUTOR CONSOLIDATED PROMPT, patched by V107 TUTOR SCROLL AND LOCK PATH FIX. This single prompt replaces all earlier blocks.'),
            N'Opening a screen, selecting a field, typing a value and saving are each their own turn.',
            N'Opening a screen, selecting a field, typing a value and saving are each their own turn. Scrolling is an action too: if the item to click may be out of view, first ask whether the learner can see it; if not, give one turn to scroll until it is visible, then one turn to click it. Never write scroll and click in one turn.'),
            N'  5. Choose DDL in that list (not SearchAbleDDL or MultiSelectDDL).',
            N'  5. Choose DDL in that list (not SearchAbleDDL or MultiSelectDDL). The list is long: if DDL is not visible, give one turn to scroll the list until DDL is visible, then one turn to click DDL.'),
            N'  7. Scroll and click Leave Status in the Datasource Selector (remind that some names appear more than once; picking the wrong one is a common mistake).',
            N'  7. Click Leave Status in the Datasource Selector. If it is not visible, give one turn to scroll the list until it is visible, then one turn to click it. Remind that some names appear more than once; picking the wrong one is a common mistake.'),
            N'- Conditional Lock or Hide opens "Data Model Condition Lock". It is meant for rules that depend on a condition.',
            N'- Conditional Lock or Hide is an entry in the left menu of the data model Edit screen titled "Application Builder: Leave Request Management" (reached with the pencil icon on the data model row and Edit). Tell the learner to look there; do not send them to the Data Model Design list for it. It opens "Data Model Condition Lock". It is meant for rules that depend on a condition.')
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt LIKE N'%V106 TUTOR CONSOLIDATED PROMPT%'
  AND SystemPrompt NOT LIKE N'%V107 TUTOR SCROLL AND LOCK PATH FIX%';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 107 THEN 107 ELSE Version END
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt LIKE N'%V107 TUTOR SCROLL AND LOCK PATH FIX%';
GO
