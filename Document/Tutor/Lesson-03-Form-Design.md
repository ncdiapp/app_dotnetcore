# Lesson 3: Design the entry form (Leave Request)

Status: DRAFT v0.1. The screens and buttons below were opened in a running app on 2026-12-02 (see [Verification-Lessons-3-4.md](./Verification-Lessons-3-4.md)). Changing a layout and saving it was **not** verified. Steps marked **(not verified)** have not been tried on screen.

## Goal
By the end you know where the entry form for Leave Request lives, what the agent already laid out for you, and how to open a live preview. You will not write code.

## What you need first
- Lesson 2 done: the data model "Leave Request Management" exists (it is listed under 1. Form Model).
- Permission to edit the application.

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
12. **(not verified)** Show Status but keep it from being edited. Look under **Conditional Lock or Hide** in the left menu.
13. **(not verified)** Make fields required. The Field Setting panel has no "required" box. Look under **Conditional Lock or Hide** or in **Data Model Design**.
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
- **Trusting the tab title.** The setup screen can reuse another application's tab title.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step.

## Open questions for the reviewer
1. Where are Required and Read-only set? (Candidate: Conditional Lock or Hide.)
2. Does dragging a field from the left palette onto the canvas work without a mouse trick, and is it safe for a beginner?
3. Is **Reset Layout** safe, and what does it reset?
4. Should the Tutor teach layout at all, or only preview and rename labels?
