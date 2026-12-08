# Lesson 6: Approve and reject requests (status-based approval)

Status: DRAFT v0.1. Part A was looked at and Part B was done in a running app on 2026-12-04 (see [Verification-Lessons-5-7.md](./Verification-Lessons-5-7.md)). Steps marked **(not verified)** were not tried.

## Goal
Let a manager take a **Submitted** request, set it to **Approved** or **Rejected**, add a comment, and see the request leave the pending list. You will not write code.

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Read this first: what the platform does and does not offer
The original plan was a step-by-step approval **workflow** (employee submits, manager approves). In the test app that is **not available as a point-and-click tool**:
- The builder's left menu has a **Workflow** section, but it only shows "This section is under development." (seen on screen).
- On a field, the Field Setting panel has a **Workflow Trigger** box, but in the source code clicking it only shows "Workflow Selector - To be implemented" (read from the code, not clicked).
- The main-menu **Workflow Automation** screen is for automations such as imports and batch jobs, not for form approvals (see Part A).

So this lesson teaches the approval with what works today: the **Status** field, the **Manager Comment** field and the filtered list from Lesson 5. It is honest about its limits at the end.

## What you need first
- Lesson 3 done (Status is a dropdown with a default of Draft).
- Lesson 5 done (the Status filter on the list).

## Ideas in 60 seconds
- Approval here means **changing the Status** of a request: Draft, then Submitted, then Approved or Rejected.
- The **manager** finds Submitted requests with the Status filter, opens one, changes Status, writes a comment and saves.
- Nothing runs automatically. A person makes each change.

## Steps

### Part A: See what Workflow Automation is (look only)
1. **Open it.** In the left menu click **Workflow Automation**. A list shows existing workflows with ID, Name, Modified Date, Created Date and Description. In the test tenant these were other test items ("SQL Insert Test 1", "New Root 2").
2. **Look at Create Workflow.** Click **Create Workflow**. A **New Workflow** screen opens with **Workflow Settings** (Name, Description) and a **Parameters** table (Workflow Automation Id, Workflow Setting Name, Start Time, End Time, Progress Status and similar, with a "Mapping To Batch Log Description" box). Toolbar: Refresh, Save, Save As, Add To App Menu. This is a task and batch tool with a run log.
3. **Leave without saving.** Do not save a test workflow in a shared tenant.

### Part B: Decide a request (verified)
4. **Make sure there is something to decide.** The sample data has requests with Status Submitted. (A new request starts as Draft; the employee changes Status to **Submitted** and saves. **(not verified for a new request)**)
5. **Find the pending requests.** Open the list (My Leave Tracker, Leave Request Management). In the **Status** filter choose **Submitted** and click **Search**.
6. **Open one request.** Click the pencil icon at the start of its row. The entry form opens with the saved values. **Save** is grey until you change something.
7. **Decide.** Open the **Status** dropdown and choose **Approved** (or **Rejected**). Click in **Manager Comment** and type a short comment, for example "Approved. Enjoy the trip."
8. **Save.** Click **Save**. Status and comment stay on the form.
9. **Check the list.** Open the list again, Status = Submitted, Search. The request you decided is gone from the pending list (2 rows became 1 in the test).

Also seen on Save: **Days recalculated by itself** (a sample row showed 3 for 07/01 to 07/05; after Save it showed 5). Formulas run on Save as well as on the **Calculation** button.

### Part C: Undo (for practice data)
10. To put a practice request back, open it, choose **Submitted** in Status, clear Manager Comment and Save. The test row was restored this way.

## What this does not do (say it plainly)
- No automatic next step, no email or message to the manager or the employee.
- Anyone who can open the form can change Status. Nothing in this lesson stops an employee from approving their own request.
- **(not verified)** Locking the form after Approval is the job of **Conditional Lock or Hide** (Lesson 3, Part D, step 13). It was opened but no rule was built.
- **(not verified)** A true approval workflow with routing needs product work, or the Workflow Agent that is being built separately. Ask the product owner before promising it.

## Check yourself
- [ ] You can explain why this lesson uses Status instead of the Workflow section.
- [ ] You decided one Submitted request and saw it leave the pending list.
- [ ] You can name two things the approval does not do.

## Common mistakes
- **Expecting the builder's Workflow section to work.** It says "under development".
- **Saving a test workflow in Workflow Automation.** It is a shared tenant tool for automations.
- **Forgetting to click Save.** The status only changes after Save.
- **Deciding the wrong row.** Check the employee name before choosing Approved.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step.

## Open questions for the reviewer
1. Will the Workflow section in the builder and the Workflow Trigger picker be finished? If yes, this lesson should be rewritten around them.
2. Can Status be limited so only a manager role can set Approved or Rejected?
3. Can a rule lock the form once Status is Approved (Conditional Lock or Hide), and what does its Condition Field need?
4. Should the Tutor mention the Workflow Agent, or wait until it is released?
