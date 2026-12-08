# Lesson 2: Create your app and its data model (Leave Request)

Status: DRAFT v0.2. Steps 1-10 were walked through in a running app on 2026-12-02 (see [Verification-Lessons-0-2.md](./Verification-Lessons-0-2.md)). Anything still marked **(not verified)** has not been checked on screen.

## Goal
By the end you have an application called **My Leave Tracker** with a **Leave Request** data model that holds the information needed to ask for time off. You will not write code.

## What you need first
- Lesson 0 done: you understand the no-vibe-coding approach and chose a learning mode.
- Lesson 1 done: you have a confirmed plan for the first release (who uses it, what information, what outcome).
- The AI model is configured for your tenant. If the App Builder Agent does not answer, ask your administrator.

## Ideas in 60 seconds
- An **application** is the whole app. A **data model** describes one kind of record inside it: what you keep about each leave request.
- A **field** is one piece of information on it (a date, a choice, some text).
- A **dropdown** takes its choices from a reusable list. The platform calls these lists **Entity List Of Value**.
- You describe what you need; the **App Builder Agent** builds it. You approve the plan before the table is built.

## Why we use the App Builder Agent here
The manual ways to create a data model are not for beginners:
- **From Database** needs tables that already exist.
- **From Form** and **From Excel** show "not yet implemented" (from the source code; not clicked in this test).

## Steps

### Part A: Create the empty application
0. **Use two browser tabs.** A *browser tab* is the label at the very top of the browser window, above the address bar. A *platform tab* is a small label inside the platform page (Home, My Applications). They are different. Click the **Tutor** button at the top of the platform: it opens the Tutor in its own browser tab titled **AppBuilder Tutor** (no left menu). Keep it open. Do all clicking in your original browser tab, the one with the left menu. If you opened the Tutor from the left menu instead, close that platform tab and use the Tutor button.
1. **Open the agent (in your original browser tab, the one with the left menu).** In the left menu, open the **AI Agent** group and click **App Builder Agent**. Do not pick similar names such as "App Builder Agent --test". After each build step, return to the Tutor browser tab and say what the agent reported.
2. **Start a new chat.** Click **+ New** in the chat list, then type: `Please create a new empty application named My Leave Tracker.` and press Enter.
3. **Wait for the result.** The agent creates the application straight away. It does **not** ask for confirmation. It reports the application name and an id.

### Part B: Describe the data model
4. **Describe what you need**, in the same chat. You can paste:
   > Create a Leave Request data model in My Leave Tracker with these fields: Employee (text, required), Leave type (dropdown: Annual, Sick, Personal, Unpaid, required), Start date (date, required), End date (date, required), Days (number, calculated later), Reason (long text), Status (dropdown: Draft, Submitted, Approved, Rejected; default Draft), Manager comment (text).
5. **Wait about one to two minutes.** The agent first creates two dropdown lists (Leave Type and Leave Status). Then it shows a card titled **Schema Review: Approve Before Building**.
6. **Read the card, then approve.** It lists one table (its name starts with `LeaveTrack_`) and its columns: Id, Employee, LeaveTypeId, StartDate, EndDate, Days, Reason, StatusId, ManagerComment. Click **Approve - Build it**. **Reject - Change schema** lets you ask for changes.
7. **Read the summary.** It lists the table, the data model and the dropdown lists it created. It may also mention a navigation menu entry, a search view and **sample rows**. You did not ask for these. The sample rows are practice data, not real requests.

### Part C: Check the result
8. **Open the setup screen.** Open **My Applications**, point at the **My Leave Tracker** card and click **Configuration**. (Do not click **Remove**.) The setup screen (My Application Editor) opens on **Data Model Design**. *(Not verified: how a first-time learner reaches the My Applications page. It was already open as a platform tab in the test.)*
9. **Find the data model.** Press **Refresh**. You should see **Leave Request Management** (the agent chose this name) in the grid under **1. Form Model**.
10. **Find the dropdown lists.** Click **Entity List Of Value** in the left menu. You should see **Leave Status** and **Leave Type**, both of type Simple Value List.

Optional, not verified: open the pencil menu at the start of the data model row to look at its fields.

## Check yourself
- [ ] A data model with a name like "Leave Request Management" appears under 1. Form Model.
- [ ] Entity List Of Value contains Leave Type and Leave Status.
- [ ] The Schema Review card showed all eight fields (Days included).

Not verified: that Status starts as Draft, and which fields are required. Check these on screen and tell the tutor what you see.

Tutor check (read-only): not available yet. Phase 2 adds tools that let the tutor look at the application.

## Common mistakes
- **Expecting the exact name "Leave Request".** The agent picks the name. Look for one that matches.
- **Trusting the platform tab title.** The setup screen can open in a reused platform tab that still shows another application's name. Rely on the card you clicked.
- **Waiting for a confirmation when creating the empty app.** There is none. The only approval step is the Schema Review card.
- **Clicking Remove on the application card.** It removes the application.
- **Typing "Days" values by hand.** It is a plain number now. The calculation comes in lesson 4.
- **Looking for "Entity" to find your data model.** Entity List Of Value holds dropdown choices, not your data model.
- **Being surprised by the extras.** The navigation menu entry, the search view and the sample rows are added by the agent on its own.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step. Resetting to a saved checkpoint is a later feature (Phase 3); until then, ask a facilitator to load the lesson's checkpoint through Import Config.

## Open questions for the reviewer
1. Should the empty application be created only after the learner confirms? (Today it is created immediately.)
2. Should sample rows be opt-in? Today they are added without being asked.
3. Does the Status dropdown default to Draft, and are the fields marked required?
4. Which data source does the agent use, and should the learner ever see that choice?
5. Can the Assistant on the right of the setup screen be used instead of the App Builder Agent page? (Not tried; it showed "App Builder Agent --test".)
