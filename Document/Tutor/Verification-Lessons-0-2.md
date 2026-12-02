# Verification report: Tutor and Lessons 0-2

Date: 2026-12-02
Method: ran the app locally (backend on 52740, React on 3000) and walked the AppBuilder Tutor through Lessons 0-2 as a newcomer, using Playwright, on the acmeadmin3 dev tenant. The Tutor was reached from the header "Tutor" button; the build steps were run in the App Builder Agent page.
Scope: what a learner would do in Lessons 0-2. Not a full QA pass.

## Result summary
| Area | Result |
|---|---|
| Tutor agent loads, answers, asks choices (`ask_user`) | Works |
| V098 response shape ("What I heard / Why this matters / Next question") | Works |
| App Builder Agent creates an empty app | Works, but with **no confirmation** |
| Schema Review card (Approve / Reject) before the table is built | Works |
| Data model appears in Data Model Design under "1. Form Model" | Works, under a different name than the lesson said |
| Dropdown choices live in Entity List Of Value | Works (confirmed) |
| In-editor Tutor panel shows app name and learning mode | Works |
| Lesson sequence taught by the Tutor | **Wrong** (does not match the docs) |
| Tutor instructions stay visible after a question card | **Fails** (open UI bug) |
| In-editor Tutor panel layout | **Fails** (open UI bug) |

## What was created in the tenant (test data)
- Application "My Leave Tracker" (SaasApplicationId 11578).
- Entities (Entity List Of Value): "Leave Type" (4677) and "Leave Status" (4678), both Simple Value Lists.
- Table `LeaveTrack_LeaveRequest` and data model "Leave Request Management" (Transaction 9936).
- Not asked for by the test prompt: a navigation menu entry, a search/grid view, and sample mock rows.
- About 13 tutor and test chats from earlier sessions already existed.

## Findings
Status key: **Fixed (prompt)** = V099 migration. **Fixed (docs)** = doc edits in this change. **Open** = needs frontend or product work.

| # | Finding | Evidence | Status |
|---|---|---|---|
| 1 | The Tutor teaches a different lesson order than the docs. The V083 prompt says Lesson 1 = platform tour and create the empty app. The docs say Lesson 0 = welcome and learning mode, Lesson 1 = describe your process, Lesson 2 = create the app and the data model. | The Tutor skipped the Lesson 0 welcome and learning-mode choice and went straight to "Lesson 1 objective: create the app". | Fixed (prompt, docs) |
| 2 | The Tutor's explanation disappears when the question card appears. The learner sees only "Were you able to create the empty application...?" without the steps. | The "What I heard / Lesson 1 Objective / key concepts" text was visible while streaming, then absent from the page once `ask_user` rendered. | **Open** (frontend). Workaround in prompt: put the essential instruction inside the question text. |
| 3 | The Tutor gave three numbered steps in one message. | Step list in the Lesson 1 reply. | Fixed (prompt) |
| 4 | The Tutor said to "confirm when the agent asks you to proceed" when creating the empty app. The app was created immediately, with no confirmation. Only the schema step asks for approval. | `create_app_package` ran straight after the prompt. | Fixed (prompt, docs) |
| 5 | The Tutor said "click App Builder". The menu label is "App Builder Agent". The AI Agent menu also has near-duplicates ("App Builder Agent --test", two "App Report Agent" entries). | Left menu, AI Agent group. | Fixed (prompt, docs) |
| 6 | The data model is named "Leave Request Management", not "Leave Request". Dropdown fields became integer ids (`LeaveTypeId`, `StatusId`) linked to the entities. `Days` is DECIMAL. | Schema Review card and Data Model Design grid. | Fixed (docs, PRD) |
| 7 | The agent also added a navigation menu, a search view and mock rows nobody asked for. | Build summary and Created Screens list. | Fixed (prompt, docs): learners are told to expect it. |
| 8 | The editor tab was titled "Config: Project And Wo..." although it showed My Leave Tracker. The tab was reused. | Tab bar after clicking Configuration on the My Leave Tracker card. | Fixed (docs): Lesson 2 no longer relies on the tab title. Product behavior is **open**. |
| 9 | The Assistant dock exists now (right side of the editor, tabs Chat and Tools). The glossary said it did not. | Editor screenshot. | Fixed (docs, prompt) |
| 10 | The editor's left menu has Application Properties, Data Model Design, Data Model Template, Entity List Of Value, Report & View and Import Config. It has no Database, Workflow or Menu Setting sections. | Editor screenshot. | Fixed (docs, prompt) |
| 11 | The in-editor Tutor panel is unusable at 1600x900: the chat column is about 130 px wide (one word per line) and the Tool Activity pane takes the rest. A typed question showed no reply. | Panel screenshot. | **Open** (frontend) |
| 12 | The Tutor's starter chips are generic ("What can you help me with?"), not lesson-specific. | First screen of the Tutor chat. | **Open** (UX) |

## Re-test after V099 (2026-12-02)

V099 was not applied at first. The startup migration runner stops at the first failing script, and `V095__WorkflowConfiguratorAgent_xhu.sql` had `GO-- ── Subscriptions…` on one line (line 403), so the runner sent "GO" to SQL Server and failed on every tenant. That blocked V096 to V099. Fix: a newline after the `GO`. After a backend restart the migrations ran with no errors in the log.

Re-test with the same first message ("Hi, I'm new here and I have never built an app"):

- **Fixed: welcome first.** The Tutor opens with a welcome and a learning-mode choice (Learn with me, Build with me, Show me first).
- **Fixed: lesson order.** After "Learn with me" it offers "Ready to begin Lesson 1?", and Lesson 1 asks about the goal of the first version. App creation is no longer called Lesson 1.
- **Fixed: one question per turn**, with a "What I heard / Why this matters" lead-in.
- **Found, then fixed: the question card did not render markdown.** The text showed literal `**Leave Tracker**` and `**Current Summary:**`. V100 adds a prompt rule "no markdown symbols in ask_user text". Re-test with V100 applied: the cards use plain sentences and dash lines, with no asterisks.
- Still open: the explanation text is replaced by the question card (the part before the card now sits inside the card, so it is readable, but the earlier turns collapse to one line).
- **Lesson 2 guidance re-checked (V100 applied).** The Tutor's outline matches the verified steps: open "App Builder Agent" under "AI Agent" in the left menu (and avoid entries with test names), create an empty application named My Leave Tracker, describe the data model, review the "Schema Review" card and click "Approve - Build it", then check in "Data Model Design" with "Refresh". It also offers "I do not see AI Agent in my menu" as a fallback.
- Not re-run: the App Builder Agent part itself. It would create a duplicate application in the tenant. Only the Tutor's instructions were checked, not the build.
- Small slips seen: the dropdown explanation listed "Approved" among the leave types (it is a status). The chat input is disabled while a question card is open, so a learner cannot type a free question until they answer or cancel (the cards do offer "I have a question first").

## Not verified
- The "not yet implemented" messages on Create Data Model From Form and From Excel (taken from source, not clicked).
- That Status defaults to Draft. The agent's own summary lists the Status dropdown but not its default.
- Whether each column is required. The Schema Review table did not make nullability readable.
- The Tutor's answer inside the My Application Editor panel (no visible reply because of finding 11).
- Lesson 1 conversation (the Tutor never reached it).
- Whether Lessons 3-7 match the product (not written yet).

## Open items for product and frontend
1. Keep the Tutor's explanatory text visible when `ask_user` renders (finding 2). Until fixed, V099 asks the Tutor to put the key instruction in the question text.
2. Fix the Tutor panel layout in My Application Editor (finding 11).
3. Update the editor tab title, or avoid reusing another app's tab (finding 8).
4. Decide whether the App Builder agent should create the empty app only after confirmation, and whether sample data should be opt-in (findings 4 and 7).
5. Consider lesson-specific starter chips (finding 12).
