# Verification report: Lessons 5 to 7 (2026-12-04)

Walked in a running app (dev server, tenant acmeadmin3) on "My Leave Tracker" (application 11578), data model "Leave Request Management" (9936), list/report 8713. The backend was started from the pre-merge build. No Tutor prompt block exists yet for these lessons.

## Lesson 5: lists and filters (verified)
| Item | Result |
|---|---|
| Path | My Applications, My Leave Tracker, Configuration, left menu **Report & View**. "Report List:" shows one row (id 8713, "Leave Request Management", type Management). |
| Report List toolbar | Refresh, Create, Import, Edit, Delete, Filter. Create offers "Regular Report" and "Eshop Category Search". |
| Report & View Editor | Opens from the row pencil. Report Name, Description, Default View, Dataset. Tabs Filters and Report Views. Toolbar: Refresh, Save, Advanced Options, Save As, Create DDL Entity, API Settings, Add To Main Menu, Test Run. |
| Add Filter | "Field List" window (field, data type). Picked StatusId. New row: Control Type TextBox, Operation Equals, empty Entity List of Value. |
| Make it a dropdown | Control Type list has about 30 types; choose **DDL** (SearchAbleDDL and MultiSelectDDL also exist). The Entity cell then shows a magnifier. |
| Datasource Selector | Long list with duplicate names (for example four "Activity Type"). One "Leave Status" was found by scrolling; selecting it set EntityId 4678. |
| Save | "Saved". Display text set to "Status". |
| Real list | A **Status** filter ("=" and a dropdown) appears. Choose Submitted, Search: **2 rows** (Charlie Brown, Fiona Gallagher). |
| Report Views | View "Leave Request Management": Name, Description, Data Service, View Type (Grid View), Grid Output Mode, Is Mass Update View, then a **View Fields** grid (Sort, Field Name, Display, Control Type, Entity, IsFilterByCurrentUser, IsVisible, IsGroupBy, OrderByLevel and more). |
| Rename a column | Display of StatusId set to "Status" (real double-click edit), view Save then top Save, both "Saved". After reopening the list the header reads **Status**. An already open list tab keeps the old layout until it is reopened. |

Not tested: Save As, a default filter value, IsFilterByCurrentUser, Add To Main Menu, Test Run, Regular Report.

## Lesson 6: approval (partly verified, with a product gap)
- **Builder > Workflow** shows only "This section is under development. Full implementation to be added based on AngularJS ApplicationFormBuilder." (seen on screen).
- **Field Setting > Workflow Trigger:** in `FieldSettingToolbox.tsx` both the box and the "W" button run `alert('Workflow Selector - To be implemented')`. Read from code, not clicked.
- **Workflow Automation** (left menu) lists two other test workflows and offers Refresh and Create Workflow. "New Workflow" has Workflow Settings (Name, Description) and a Parameters table (batch-log oriented). The design document `Workflow-Agent-Design.md` describes this module as data-integration automation (import, export, batch, scheduler), not form approval. Nothing was saved there.
- **Status-based approval, verified on request 6 (Fiona Gallagher, Submitted):** opened from the list pencil, Status set to Approved, Manager Comment "Approved. Enjoy the trip.", Save. Both kept. The Status = Submitted filter then returned **1 row** (it returned 2 before).
- **Finding:** **Days recalculated on Save** (3 became 5 for 07/01 to 07/05). The mock row's Days was wrong; the formula corrected it. Lesson 4 said formulas only run on Calculation; they also run on Save.
- Row 6 was then restored to Submitted with an empty comment. Its Days stays 5 (was 3).
- Not tested: a new request going Draft to Submitted, Conditional Lock or Hide rules, restricting who can set Approved.

## Lesson 7: wrap-up (mostly not verified)
- **Application Properties** has only Application Name, Sort Order (324), Description, plus Refresh and Save. No permissions.
- **Left menu group "Application Configuration"** lists one "Config: <application>" entry per application. This explains the earlier finding that the setup tab keeps another app's title: the tab belongs to the menu entry, and clicking "Config: Project And Workflow" opened application 5602, not My Leave Tracker. Always enter through My Applications and the application card.
- **Settings card** (My Applications, "Company and System Settings") opens "System Setting", a long list of system keys and tokens. It is not a learner screen. Nothing was changed or recorded here.
- **User menu** (top right) has only My Profile and Logout.
- `routes.shared.tsx` has routes for user management, company security, root menu management and report management. They were **not** reached from a normal menu in this test, so permissions are not verified.

## V102 prompt block applied and tested (2026-12-04)
- `V102__AppBuilderTutorLessons5To7_xhu.sql` was applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS. In TenantDB_ACME3 the Tutor row is Version 102 with the marker present; the prompt is now **31,234 characters** (V101 left it at 22,609). The backend was started the same way as for V101 (Development, port 52740) from the pre-merge build; the V101 migration from the workflow merge was not copied to the build output and was not applied.
- **Test 1, trap question** "Can I build an approval workflow in the Workflow section so my manager approves leave requests automatically?" The Tutor answered no, said the builder Workflow section is under development, and offered status-based approval. Correct and honest.
- **Test 2, follow-up** The Tutor described employee Submitted, manager filter, Approved or Rejected with a comment, Save, and the request leaving the pending view, and said it sends no emails and enforces no role locks. Matches Lesson 6. That turn gave a three-bullet overview, not one action.
- **Test 3, permissions** The Tutor said access and roles are managed by administrators and to consult them. Correct. It also stated that Conditional Lock or Hide can lock the form once Status equals Approved as a fact. V102 marks that as not verified (no rule was built), so this is a small overclaim.
- **Test 4, Lesson 5 question** "How do I add a Status filter ... so a manager sees only submitted requests?" Steps 1 to 4 matched the verified path (Configuration, Report and View pencil, Add Filter StatusId, DDL with the Leave Status list). Step 4 packed three actions into one turn (Control Type, magnifier, pick the list), against the one-action rule, and the first turn had no "What I heard" lead-in. The test stopped at step 4; Parts C and D (try the filter, rename the column) were not walked.
- Not tested: the Lesson 7 wrap-up turns, the Lesson 5 later steps, a brand-new learner start.

## V103 prompt block applied and tested (2026-12-04)
- `V103__AppBuilderTutorOneActionAndCaveats_xhu.sql` was copied to the build output and applied at backend start (log: "applied 1 script(s)" to AppTenantTemplateDB, TenantDB_ACME3, TenantDB_CGS). The prompt length and Version were not read back (no direct DB login from this machine); the behaviour change below is the evidence.
- **Test 1, Lesson 5 Status filter** (new chat, same question as the V102 test). Every turn now starts with "What I heard:" and "Why this matters:". Turns went: Configuration; Report and View; pencil; Add Filter; select StatusId and Ok; Control Type DDL; **magnifier on its own turn** (Step 7). The V102 problem of packing Control Type, magnifier and list pick into one turn is fixed. Not walked: Datasource Selector pick, Display Name, trying the filter.
- **Remaining slip:** Step 5 still joins two clicks ("Select StatusId and click Ok") and Step 6 joins "click the cell and select DDL". Minor; tighten the wording if it matters.
- **Test 2, Conditional Lock** ("Can I use Conditional Lock to lock the form once Status is Approved?"). The Tutor said "I believe ... designed for rules like this, but this specific configuration has not been fully verified in this application yet" and offered to open the screen together. The V102 overclaim is fixed.
- Not retested: the status-based approval overview (V103 section C) and the permissions handoff.

## V104 prompt block applied and tested (2026-12-04)
- `V104__AppBuilderTutorSplitPickAndConfirm_xhu.sql` was applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (log: "applied 1 script(s)").
- **Test 1, Lesson 5 filter, normal pace** (new chat, learner says they are already on the Filters tab). The Tutor skipped the finished steps and started at Add Filter. Turns went: Add Filter; click StatusId; click Ok; click the Control Type cell; choose DDL. Each had a lead-in, one action and one question. Pick and confirm are now separate turns. Not walked: magnifier through Save.
- **Test 2, "go faster"** (new chat: "Please go faster, I know the screens"). The Tutor sent one turn with three actions: click the Control Type cell, choose DDL, click the magnifier. V104 section C allows at most two actions on one screen, so the cap was **not** respected. The turn also had a blank line between lead-in lines.
- Open: tighten the go-faster clause (state a hard limit of two, give a worked example) or remove it. Decision: remove it (V105).

## V105 prompt block applied and tested (2026-12-04)
- `V105__AppBuilderTutorNoGoFaster_xhu.sql` removes the go-faster exception. Applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (log: "applied 1 script(s)").
- **Test, "go faster"** (new chat, same message as the V104 failure: "Please go faster, I know the screens. How do I make it a dropdown showing Leave Status?"). The Tutor sent **one action**: click the Control Type cell, with the question "Does a list of control types open?". It kept a short lead-in, dropped the "Why this matters" line, and said it goes one single click at a time so the learner can confirm quickly. Passes.
- Test note: after the restart the React dev server's proxy stopped answering (requests stayed pending while the backend answered directly), so the dev server was restarted. This is a test-setup issue, not a Tutor issue.
- Not retested: the rest of the Lesson 5 turns (magnifier through Save).

## V106 consolidated prompt applied and tested (2026-12-04)
- `V106__AppBuilderTutorConsolidatedPrompt_xhu.sql` **replaces** the stacked prompt (V083 base plus V098 to V105 blocks) with one prompt of about 30,600 characters (was about 38,000). No new facts: every verified fact and rule is kept once, in its final form. Applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (log: "applied 1 script(s)"). Prompt length and Version were not read back (no direct DB login); the six regression checks below are the evidence.
- **Test 1, new learner** ("I am new here and have never built an app"): Lesson 0 welcome with the no-vibe-coding line, the approve-every-change line and the three learning modes, ending with one question. Pass.
- **Test 2, workflow trap:** says the builder Workflow section is under development, offers status-based approval, one question. Pass.
- **Test 3, Conditional Lock:** "I believe ... has not been checked in this app", offers to open it together. Pass. Small imprecision: it points to the Data Model Design setup screen, but the screen is reached through the data model Edit screen.
- **Test 4, permissions:** says detailed roles and field permissions are not verified in this guide and to ask the system administrator; adds that anyone who can open the form can update Status. Pass. Answered as a normal message with three bullets, not a question card.
- **Test 5, Lesson 5 at normal pace** (learner says they are already on the Filters tab): turns went Add Filter, click StatusId, click Ok, click the Control Type cell, choose DDL. One action each, each with a lead-in. Pass. Minor: the DDL turn says "scroll and click DDL".
- **Test 6, go faster:** one action (click the Control Type cell), with one sentence saying each turn is a single click. Pass.
- Not walked: the Lesson 5 turns from the magnifier to Save, Lessons 6 and 7 turn by turn, Lessons 2 to 4 through the Tutor.

## V107 scroll and lock-path patch applied and tested (2026-12-07)
- `V107__AppBuilderTutorScrollAndLockPath_xhu.sql` patches three V106 lines in place with a guarded REPLACE (scroll rule in section 1.1, Lesson 5 steps 5 and 7, Conditional Lock location). Applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (log: "applied 1 script(s)"). Prompt text was not read back (no direct DB login), so the behaviour below is the only evidence that the replacements matched.
- **Scroll rule, Datasource Selector** ("I clicked the magnifier, the Datasource Selector is open, how do I pick Leave Status?"), sampled twice. Both times the Tutor asked whether Leave Status is visible and offered "I cannot see it, I need to scroll" as a separate path, instead of "scroll and click". Pass (2 of 2). One sample also added the duplicate-name warning.
- **Go faster:** one action (click the Control Type cell) plus one sentence saying each turn is a single click. Pass.
- **Conditional Lock, first answer** sampled twice. Run 1: the card had only the question ("Would you like to open the Conditional Lock screen together...?"), with **no lead-in and no "I believe ... not checked" caveat**. Run 2: lead-in and caveat present. So the caveat is not reliable.
- **Conditional Lock, walk-through (run 2): FAIL on the V107 target.** The route was right (My Applications, Configuration, pencil on the data model row, Edit). After the learner answered Done to "Did you click Edit?", the Tutor said "You opened the Data Model Condition Lock screen" and asked what the learner sees. It **never told the learner to click Conditional Lock or Hide in the left menu**, and it stated a screen as opened that the learner had not opened. The V107 wording ("tell the learner to look there") was not enough.
- **Lead-in dropout:** 2 of 5 first turns in this session had no "What I heard" line (Conditional Lock run 1, Datasource Selector run 1). The six V106 checks on 2026-12-04 all had it. The sample is small and the model is not deterministic, so this is a risk to watch, not a proven regression from V107.
- Minor: the Lesson 3 first turn says "hover over your Leave Tracker card, and click Configuration" (two verbs in one turn).
- Test setup: after the backend restart the React dev server stalled again and was restarted. The AppBuilder Tutor tab was gone from the tab bar after a reload; the Tutor opens from the left menu, group AI Agent. A second browser tab on a router page appeared during the run; it was not opened by the test.

## V108 lock-path turns patch applied and tested (2026-12-08)
- `V108__AppBuilderTutorLockPathTurns_xhu.sql` patches V106 and V107 text in place with a guarded REPLACE (Conditional Lock path as five turns, caveat inside the card, lead-in required on every turn, only state what the learner confirmed). Applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (log: "applied 1 script(s)"). Prompt text was not read back (no direct DB login); the behaviour below is the evidence.
- **Conditional Lock walk-through: PASS.** First answer had the lead-in and "I believe it can lock fields when a condition is true, but this has not been checked in this app" inside the card. Then, one action per turn: Configuration; pencil on the Leave Request Management row; Edit ("Do you see a screen titled Application Builder: Leave Request Management?"); **click Conditional Lock or Hide in the left menu** ("Did a screen titled Data Model Condition Lock open?"); and only after the learner answered Yes, "describe in your own words what you see". The skipped-step failure from V107 did not recur. Each turn had a lead-in.
- **First-turn sampling, 5 fresh chats:** lead-in present in 5 of 5 (Conditional Lock x2, Datasource Selector, required Employee field, workflow trap). The I-believe caveat was present in both Conditional Lock samples. The workflow answer said the Workflow section is under development. (V107 session: lead-in missing in 2 of 5.) Small sample, so the dropout is reduced, not proven gone.
- **Still open, minor:** the first step of Lessons 3 and 5 packs three verbs ("go to My Applications, hover over the card, and click Configuration"). The Datasource Selector sample said "look at the list and click Leave Status"; only the first 430 characters were captured, so whether it then offered the scroll path was not checked in that sample.
- Test setup: this time the backend and the dev server were restarted together (dev server started after the migration applied), and the page loaded without a stall.

## Product findings
1. Builder Workflow section is a placeholder; Workflow Trigger is not implemented. The approval flow in the PRD cannot be built point-and-click.
2. The Datasource Selector lists duplicate entity names across applications, which invites picking the wrong list.
3. An open list tab does not pick up report changes until it is reopened.
4. Typing a page address into the browser loses the tab session (redirects to Home, or "session data is unavailable" on a form).
5. The mock rows have wrong Days values until a Save recalculates them.

## What was changed in the tenant (test data)
- Report 8713 now has a **Status** filter (DDL, entity Leave Status 4678, display "Status"). Remove it with Remove Filter on the Filters tab, then Save.
- View field **StatusId** now has display text "Status". Rename it back the same way if needed.
- Request **6** (Fiona Gallagher): Days is now 5 (was 3). Status and comment are back to Submitted and empty.
- No workflow was saved. No setting was changed.

## Not verified
- Permissions and roles, Add To Main Menu, Regular Report, Save As, Conditional Lock rules, a new request going to Submitted, the Tutor's answers for these lessons.

## Next steps
1. Decide whether to keep Lesson 6 as the status-based approval or wait for the Workflow Agent (product owner).
2. Walk the permissions screens with an administrator account, then complete Lesson 7.
3. Write a V102 prompt block for Lessons 5 to 7 (V101 covers Lessons 3 and 4 only; its text says Lessons 5 to 7 have no steps).
