# Verification report: Lessons 3 and 4 (2026-12-02)

Walked in a running app (dev server, tenant acmeadmin3), on the test application "My Leave Tracker" (id 11578) and its data model "Leave Request Management" (id 9936). No prompt change was made for these lessons yet.

## What was verified on screen
| Item | Result |
|---|---|
| Path to the designer | My Applications > card > Configuration > Data Model Design > pencil > Edit opens "Application Builder: Leave Request Management". The tab was labelled correctly this time. |
| Builder left menu | Editing Form Design, Printing Form Design, Data Model Design, Data Model Operation, Calculation Validation Flow, Data Load Settings, Conditional Lock or Hide, Internal Data Transfer Data Model, Report, Navigation, Workflow. |
| Data Model Design (builder) | Main Properties (name, type MasterDetail, file folder, several checkboxes including "Is Show Save Button" checked and "Is Show Calculate Button" unchecked) and a Unit Structure listing the nine fields. Field names show with spaces: Start Date, End Date, Manager Comment. |
| Editing Form Design | Titled "Flex Form Design". Palette with Layout Elements (Table, Tab, Stack Container, Space, Literal Content) and the data model fields. The agent had already laid out two columns with Placeholder slots. |
| Form Setting | Form Name, Description, Max Width (1000 px). |
| Field Setting (Status) | Database Column StatusId, Display Name Status, Control Type DDL, Formula "=", Workflow Trigger, Width 24/24. No "required" or "read-only" box here. |
| Run Test | "Save Before Preview" box (Save & Preview / Preview Without Saving), then a "Form Preview" window with all fields. Days shows 0. |
| Formula Builder | Opens from the Formula box of a field (Days). Expression mode, field buttons, operators, six helper functions plus three JSON functions. Field variables use internal numbers, for example `[Days_32530]`. |
| Saving a formula | Saved with "Formula Saved Successfully" and "Form saved successfully". |
| Calculation Validation Flow | Empty table "Form Field Formula" with Add Formula and Delete Formula. Add Formula adds a row with Operation Type "Assignment" and an Assign To Field shown as `[Id_32525]`. Refresh discards the unsaved row. |

> **Update 2026-12-03:** Finding 1 is resolved. Date minus date never produced a number, so the formula `[EndDate] - [StartDate] + 1` was the cause, not the Calculation button. With `DaysBetween([EndDate], [StartDate]) + 1` the Calculation button fills Days on the real entry form. See [Lesson-04-Formulas-and-Rules.md](./Lesson-04-Formulas-and-Rules.md). The findings below are kept as history.

## Findings
1. **Days did not calculate (open, blocks Lesson 4).** After saving `[EndDate] - [StartDate] + 1` and entering 12/01/2026 to 12/05/2026 in Form Preview, Days stayed 0. Cause unknown (see Lesson 4, open question 1).
2. **No required or read-only setting found in Field Setting (open).** Candidate screen: Conditional Lock or Hide, not opened.
3. **Internal field names in formulas (product).** The builder and the formula grid show `[Days_32530]` and `[Id_32525]`. A beginner cannot read these. Teach "click the button", never "type the name".
4. **Placeholders look like fields (docs).** Lesson 3 explains them.
5. **Form Preview with unsaved changes asks to save first (docs).** Lesson 3 says to choose Preview Without Saving unless the change is wanted.

## Follow-up: Calculate button test
- Ticked **Is Show Calculate Button** (Data Model Design screen, Main Properties) and saved ("Saved Successfully").
- **Run Test / Form Preview still shows no buttons** (Save is also hidden there although it is ticked), so the preview cannot test calculation.
- The real entry form (left menu, My Leave Tracker, Leave Request Management, + Create) now shows a purple **Calculation** button.
- Entered 12/01/2026 and 12/05/2026, clicked **Calculation** twice: **Days stayed 0**. No network request was sent, no message appeared, and the server log had no new error.
- **Conclusion:** the Calculate button was not the cause. Days did not calculate with `[EndDate] - [StartDate] + 1`. The Lesson 4 blocker stands.
- Also seen: the six sample rows the agent added have Days values that are not date differences (for example 2026-12-24 to 2026-12-31 shows 6), confirming they are mock data.

## What was changed in the tenant (test data)
- **Is Show Calculate Button** is now ticked on "Leave Request Management" (application 11578). Untick it and Save on the Data Model Design screen to undo.
- A formula `[EndDate_32529] - [StartDate_32528] + 1` was saved on the **Days** field of "Leave Request Management" (application 11578). The form layout was saved too, unchanged apart from the formula. Remove it from the Formula Builder if it should not stay.
- An unsaved row on Calculation Validation Flow was discarded with Refresh.

## Not verified
- Dragging fields or containers, grouping, renaming labels, Reset Layout.
- Conditional Lock or Hide, Printing Form Design, Data Model Operation, Data Load Settings.
- The Operation Type list, any validation rule, the end-date message.
- Whether the real entry form (not the preview) calculates Days, and whether a Calculate button is needed.
- Anything the Configurator agent can do for Lessons 3 and 4. The plan expects the Configurator agent to apply these changes; it was not run.
- The Tutor's answers for Lessons 3 and 4 (no prompt block exists yet).

## Next steps
1. Answer the Lesson 4 open questions (ask the owner of the formula engine, or run the real entry form with Is Show Calculate Button on).
2. Open Conditional Lock or Hide for required and read-only.
3. Then add a V101 prompt block for Lessons 3 and 4, and update the lesson list in the Tutor prompt (V099 says Lessons 3 to 7 have no detailed steps).
