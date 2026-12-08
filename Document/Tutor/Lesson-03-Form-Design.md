# Lesson 3: Design the entry form (Leave Request)

Status: DRAFT v0.1. The screens and buttons below were opened in a running app on 2026-12-02 (see [Verification-Lessons-3-4.md](./Verification-Lessons-3-4.md)). Changing a layout and saving it was **not** verified. Steps marked **(not verified)** have not been tried on screen.

## Goal
By the end you know where the entry form for Leave Request lives, what the agent already laid out for you, and how to open a live preview. You will not write code.

## What you need first
- Lesson 2 done: the data model "Leave Request Management" exists (it is listed under 1. Form Model).
- Permission to edit the application.

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Ideas in 60 seconds
- A **form** is the screen where one person fills in one leave request.
- The App Builder Agent already made a first form from your fields. This lesson is about looking at it and improving it, not building it from nothing.
- The form is built from **containers** (boxes that hold fields) and **fields**. You arrange them visually.
- **Run Test** shows the form the way an employee will see it.

## Steps

### Part A: Open the form designer
1. **Open the setup screen.** Open **My Applications**, point at the **My Leave Tracker** card and click **Configuration**. (Never click **Remove**.)
2. **Open the data model.** In **Data Model Design**, click **Refresh** if needed. In the row **Leave Request Management**, click the pencil icon at the start of the row and choose **Edit**.
3. **See where you are.** A new screen opens, titled **Application Builder: Leave Request Management**. The left menu lists: Editing Form Design, Printing Form Design, Data Model Design, Data Model Operation, Calculation Validation Flow, Data Load Settings, Conditional Lock or Hide, Internal Data Transfer Data Model, Report, Navigation, Workflow. It may open on **Data Model Design** (the list of fields); that is fine.
4. **Open the form designer.** Click **Editing Form Design**. The title becomes **Flex Form Design: Leave Request Management**.

### Part B: Look at what the agent laid out
5. **Read the canvas.** The form is already arranged in two columns inside a box called "Leave Track Leave Request".
   - Left column: Employee, Leave Type, Start Date, End Date, Days, Reason.
   - Right column: Status, Manager Comment.
   - Light blue boxes marked **Placeholder** are empty spaces. They are not fields.
6. **Look at the palette on the left.**
   - **Add UI Element** offers layout pieces: Table Container, Tab Container, Stack Container, Space, Literal Content.
   - **Add Data Model Field** lists every field of the table (Id, Employee, Leave Type, Start Date, End Date, Days, Reason, Status, Manager Comment).
   - **Form Setting** holds the form name, a description and a maximum width (1000 px by default).
7. **Select one field.** Click a field on the canvas, for example Status. A **Field Setting** panel opens. It shows the Database Column (StatusId), the Field Display Name (Status), the Control Type (DDL, which means dropdown), a Formula box, a Workflow Trigger box and a Width slider (24/24 means full width).

### Part C: Preview the form
8. **Preview.** Click **Run Test** at the top right. If you have unsaved changes, a box asks "Save before preview?" with **Save & Preview** and **Preview Without Saving**. Choose **Preview Without Saving** unless you changed something you want to keep.
9. **Look at the result.** A **Form Preview** window shows the form with empty fields. Close it with the X.

### Part D: Improve the form (not verified)
These are the changes the Leave Tracker plan asks for. The controls exist, but the exact clicks have not been tried:
10. **(not verified)** Group the fields into **Request** (Leave Type, Start Date, End Date, Days) and **Details** (Reason) using containers from **Add UI Element**.
11. **(not verified)** Change a label by editing **Field Display Name** in the Field Setting panel.
12. **Read-only and required live in the data model, not in Conditional Lock or Hide (screens opened 2026-12-03, changes not tried).**
    - Open the builder, **Data Model Design**, then click the pencil icon on the unit header "Leave Track Leave Request". A window **Edit Unit** opens with a table of every field.
    - Scroll right. **IsReadonly** is a tick box per field (only Id is ticked today). **IsVisible** is a tick box (Id is hidden). **DefaultValue** is a text column (empty for all fields). **IsAllowEmpty** is a tick box (ticked for every field today, so nothing is required).
    - **Verified 2026-12-04:** un-tick **IsAllowEmpty** on Employee, Start Date and End Date, tick **IsReadonly** on Days, then click **Save** in the Edit Unit window ("Saved Successfully"). **Alter Table was not needed.** On the real entry form (+ Create) the three fields show a red asterisk, Days is greyed out, and **Save** with them empty shows "Employee is empty.", "Start Date is empty." and "End Date is empty." and adds no row. Days still fills in when you click **Calculation** (5 for 12/07 to 12/11), so a read-only field can still be calculated.
    - Click the tick boxes with the mouse. Changing a value only through the grid object does not enable Save.
    - **Status default = Draft (verified 2026-12-04).** A dropdown default is the **id number** of the list item, not the word. Draft is id 1 in the Leave Status list (Draft 1, Submitted 2, Approved 3, Rejected 4). Double-click the **DefaultValue** cell on the Status row, type `1`, press Enter, then click **Save** in Edit Unit ("Saved Successfully"). A new entry form (+ Create) opens with Status already showing **Draft**.
    - To find an id: open a new entry form and read the list in the dropdown, or open Entity List Of Value. The ids come from the order the entries were added; check them, do not assume.
13. **Conditional Lock or Hide is for rules that depend on a condition.** In the left menu it opens "Data Model Condition Lock". The toolbar has Refresh, Save, Add, Remove and Create Notification Template. A row has: Condition Field, Condition Formula (read only), Need To Hide Data Model Field, Need To Lock Data Model Field, Need To Lock Child Unit and Is Lock Data Model. Use it for "lock the form when Status is Approved", not for "always required". It was empty, and only the Add row was opened, not saved. The grid is cut off at the right, so the last columns need a scroll.
14. **(not verified)** Click **Save** (top right, available only after a change), then **Run Test** again.

## Check yourself
- [ ] You reached "Flex Form Design: Leave Request Management".
- [ ] You can name the two columns and the fields in each.
- [ ] You opened Form Preview and closed it without errors.

## Common mistakes
- **Dragging a field out of its box by accident.** Use **Reset Layout** (top right) to go back. Its exact behavior is not verified, so ask a facilitator before relying on it.
- **Mistaking "Placeholder" for a field.** It is only an empty slot.
- **Looking for the form under Report & View.** The form is under the data model, not under Report & View.
- **Expecting a field called "Status" in the database.** The database column is StatusId; the form shows the friendly name.
- **Trusting the platform tab title.** The setup screen can reuse another application's platform tab title.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step.

## Open questions for the reviewer
1. **(Located 2026-12-03)** Required (IsAllowEmpty), Read-only (IsReadonly), Visible (IsVisible) and DefaultValue are in Data Model Design, Edit Unit. **(Answered 2026-12-04)** Un-ticking IsAllowEmpty makes a field required and ticking IsReadonly locks it, both on the real entry form, with no Alter Table. The Status default is answered too (type the id `1` in DefaultValue). Still open: how does a learner see the id of "Draft" without opening the dropdown code? The messages are plain "Employee is empty." (not "required"); is that wording editable?
2. Does dragging a field from the left palette onto the canvas work without a mouse trick, and is it safe for a beginner?
3. Is **Reset Layout** safe, and what does it reset?
4. Should the Tutor teach layout at all, or only preview and rename labels?
