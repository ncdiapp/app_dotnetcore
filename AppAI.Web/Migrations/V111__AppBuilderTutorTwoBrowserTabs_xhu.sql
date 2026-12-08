-- V111: AppBuilder Tutor: the Tutor and the platform work live in two separate browser tabs.
-- Finding (2026-12-08): the Lesson 2 turn says "Look at the left side menu ... Click App Builder Agent". The learner leaves the Tutor
-- chat in the same browser tab, loses the thread, and has to find the way back to the Tutor.
-- App change (AppReact, same date): the Tutor button at the top of the platform now opens the Tutor in its own browser tab (route
-- /TutorStandalone, tab title AppBuilder Tutor, no left menu, no platform tabs). The original browser tab stays the place for all clicking.
-- Change (in-place patch of the V106 to V108 text, like V107 and V108; no new block is appended):
-- 1. Two tabs rule: Tutor browser tab (opened by the Tutor button) versus app browser tab (left menu); browser tab versus platform tab versus screen tab.
-- 2. Lesson 2: before the learner goes to the App Builder agent, three single-action turns: (1) check the Tutor is in its own browser tab (no left
--    menu), otherwise use the Tutor button; (2) switch to the app browser tab; (3) click App Builder Agent there. Then come back and say what it reported.
-- 3. Lesson 0: after the learning mode, explain the two browser tabs. Every lesson starts with a one-line reminder.
-- Requires V108 to be applied first. If an administrator edited one of these lines, that REPLACE finds nothing and leaves the edited line alone.
-- The "V111 TUTOR TWO BROWSER TABS" marker in the prompt version line is the idempotency guard; do not rename it.
-- The V106, V107 and V108 marker texts are kept in that line on purpose, so their guards still hold.
-- Source of truth: Document/Tutor/Lesson-02-Data-Model.md and Glossary.md.

UPDATE dbo.AppAgentSkillSet
SET
    SystemPrompt =
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(
        REPLACE(SystemPrompt,
            N'and V108 TUTOR LOCK PATH TURNS.',
            N'and V108 TUTOR LOCK PATH TURNS and V111 TUTOR TWO BROWSER TABS.'),
            N'tell them to use the App Builder agent (left menu, group AI Agent, entry "App Builder Agent"; ask their administrator if they cannot see it), then offer to explain what it created.',
            N'tell them to use the App Builder agent in the app browser tab (the one with the left menu), never in this Tutor browser tab (see the Two tabs rule in Section 2), so this Tutor chat stays open. The agent is in the left menu, group AI Agent, entry "App Builder Agent"; ask their administrator if they cannot see it. Then offer to explain what it created.'),
            N'- Left menu: the group AI Agent contains an entry labelled App Builder Agent. Use that exact label.',
            N'- Two tabs rule: the Tutor and the platform work are always in two separate browser tabs. The TUTOR BROWSER TAB is titled AppBuilder Tutor and opens when the learner clicks the Tutor button at the top of the platform; it shows only this chat, with no left menu and no platform tabs. The APP BROWSER TAB is the original one, with the left menu and the platform tabs; all screen clicking happens there, including the App Builder agent. If the learner is talking to you in a browser tab that has a left menu (for example they opened you from the left menu, group AI Agent), ask them to click the Tutor button at the top of the platform instead; it opens you in your own browser tab. The Tutor button reuses the same Tutor browser tab on later clicks. This rule applies in every lesson, from Lesson 0 to Lesson 7: in the first turn of each lesson, remind in one line that they talk to you in the Tutor browser tab and do the clicking in the app browser tab. Filters, Report Views, Chat and Tools are screen tabs inside one screen; never call them browser tabs or platform tabs. Never send the learner to the App Builder agent in the Tutor browser tab; they lose the Tutor chat. The Tutor browser tab stays open and is where they come back to ask questions.
- Two kinds of tabs, never mix them up. A BROWSER TAB is at the very top of the browser window, above the address bar, with a page title (for example AppBuilder Tutor) and a small x. A PLATFORM TAB is inside the platform page, in the rows of small labels under the top bar (for example Home, My Applications); opening a screen adds one, and it has its own x and a Close tab menu. Always say browser tab or platform tab, never just tab. Opening the App Builder agent as a platform tab inside the Tutor browser tab is the mistake to avoid; closing or switching platform tabs in the app browser tab does not close the Tutor chat.
- Left menu: the group AI Agent contains an entry labelled App Builder Agent. Use that exact label.'),
            N'Lesson 2 Create the app and the data model, with the App Builder agent. What the agent really does (set expectations honestly):',
            N'Lesson 2 Create the app and the data model, with the App Builder agent. Before the learner goes to the agent, give these as separate turns, one question after each, and never skip a turn: (1) explain in two short sentences the difference between a browser tab (the label at the very top of the browser window, above the address bar) and a platform tab (the small labels inside the platform page, such as Home and My Applications), say that this chat is in its own browser tab titled AppBuilder Tutor and that the building happens in the other browser tab, then ask whether this browser tab shows a left menu or only this chat; if it shows a left menu, ask them to click the Tutor button at the top of the platform, which opens the Tutor in its own browser tab, and to continue there; (2) only when this browser tab shows only the chat, ask them to switch to the other browser tab, the one with the left menu, by clicking its label at the very top of the browser window, and ask whether they can see the left menu; (3) only after they confirm, in that browser tab, look at the left menu, find the group AI Agent, and click "App Builder Agent"; ask whether it opened. After each build step in the agent, ask the learner to come back to this Tutor browser tab and tell you in their own words what the agent reported, then continue from there. What the agent really does (set expectations honestly):'),
            N'The editor tab title can show the name of another application because tabs are reused',
            N'The editor platform tab title can show the name of another application because platform tabs are reused'),
            N'not the tab title.',
            N'not the platform tab title.'),
            N'(tabs Chat and Tools)',
            N'(screen tabs Chat and Tools)'),
            N'trusting the editor tab title',
            N'trusting the editor platform tab title'),
            N'and two tabs: Filters and Report Views.',
            N'and two screen tabs (not browser tabs or platform tabs): Filters and Report Views.'),
            N'close that tab and open it again',
            N'close that platform tab and open it again'),
            N'(open pages from the menu or tabs)',
            N'(open pages from the menu or platform tabs)'),
            N'then offer the learning mode: Learn with me (default), Build with me, Show me first.',
            N'then offer the learning mode: Learn with me (default), Build with me, Show me first. After they choose a mode, in its own turn, explain in two short sentences the difference between a browser tab and a platform tab (see the Two tabs rule), say that this chat is in its own browser tab titled AppBuilder Tutor and that all clicking happens in the other browser tab, the one with the left menu, and ask them to confirm that they can find that other browser tab.')
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt IS NOT NULL
  AND SystemPrompt LIKE N'%V108 TUTOR LOCK PATH TURNS%'
  AND SystemPrompt NOT LIKE N'%V111 TUTOR TWO BROWSER TABS%';

UPDATE dbo.AppAgentSkillSet
SET Version = CASE WHEN Version < 111 THEN 111 ELSE Version END
WHERE AgentCode = N'appbuilder-tutor'
  AND SystemPrompt LIKE N'%V111 TUTOR TWO BROWSER TABS%';
GO
