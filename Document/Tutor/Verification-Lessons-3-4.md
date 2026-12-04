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
2. **No required or read-only setting found in Field Setting (located).** They are in Data Model Design, Edit Unit (IsAllowEmpty, IsReadonly). Conditional Lock or Hide is a condition-based lock/hide screen. Changing them is not tried yet.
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

## Re-test after the formula-engine fix (2026-12-03)
- Backend restarted on the 12:03 build, which includes the fix (new **DaysBetween** function). The saved Days formula on the form is now `DaysBetween([EndDate], [StartDate]) + 1`, not the earlier date subtraction.
- Real entry form, click **Calculation**: 12/01/2026 to 12/05/2026 gives **Days 5**; 12/24/2026 to 12/31/2026 gives **Days 8**. The request `ValidateAndCalculateTransactionData` returned 200.
- End date before start date (12/24 to 12/20): **Days -3**, no message, no block. The date check (Lesson 4 Part C) is still open.
- Form Preview was not re-tested (it has no buttons).
- **Finding 1 is closed:** Days now calculates on the real form. The blocker on Lesson 4 Part B is gone.

## End-date rule test (2026-12-03)
- Calculation Validation Flow, **Add Formula**, Operation Type list: Assignment, SQL Scalar Assignment, SQL Tuple Assignment, Boolean Expression Warning, Boolean Expression Error.
- Row 2: **Boolean Expression Error**, Expression `[EndDate_32529] >= [StartDate_32528]`, Warning Message "End date must be on or after the start date". Saved ("Formulas saved successfully"); the expression came back as `[EndDate_32529]>=[StartDate_32528]` and the message persisted.
- Backend semantics (AppTransactionFormulaBL): the message fires when the expression is false, or cannot be read as true or false. An Error rule that cannot be evaluated blocks the save.
- Real entry form: 12/24 to 12/20 and **Calculation** gives the red message; 12/24 to 12/28 gives Days 5 and no message; 12/24 to 12/20 and **Save** shows the message and adds no row (list stayed at 6).
- **Finding (UI, open):** the Warning Message column cannot be reached. The grid stops drawing at Condition Toggle, and pressing Tab from there wrapped to Expression, so typed text went into Expression. The message was set via the Wijmo grid object in the browser (`dataItem.WarningMessage`), then saved normally. A learner cannot do this by hand.
- Not tested: Boolean Expression Warning, blank dates, the Condition Field and Condition Toggle options.

## Conditional Lock or Hide and Edit Unit (2026-12-03)
- **Conditional Lock or Hide** opens "Data Model Condition Lock: Leave Request Management". It was empty. Toolbar: Refresh, Save, Add, Remove, Create Notification Template. Add creates a row with: Condition Field, Condition Formula (read only), Need To Hide Data Model Field, Need To Lock Data Model Field, Need To Lock Child Unit, Is Lock Data Model. It is a conditional rule screen (lock or hide when a condition is true). It has no required setting. The unsaved row was discarded with Refresh.
- **Data Model Design, Edit Unit** (pencil on the unit header "Leave Track Leave Request"): a field table with about 50 columns. Relevant values read for all nine fields: **IsAllowEmpty** ticked for every field (nothing required), **IsReadonly** ticked only for Id, **IsVisible** ticked for all except Id, **DefaultValue** empty for all, NeedValidator and ValidatorType empty. Other columns seen: DataType, UIDisplayType, Datasource (Leave Type and Leave Status entities), Legnth, IsNeedLog, ToolTip, Security.
- Answers: required and read-only are per-field tick boxes here (not in Flex Form Design, not in Conditional Lock or Hide). **Status has no default (so it does not default to Draft).** Finding 2 is located; changing the boxes was not tried.
- The Edit Unit window was closed without saving.

## Required and read-only test (2026-12-04)
- Data Model Design, Edit Unit: un-ticked **IsAllowEmpty** for Employee, Start Date, End Date; ticked **IsReadonly** for Days. Edit Unit **Save** gave "Saved Successfully". Alter Table was not clicked.
- Real entry form: red asterisk on the three required fields; Days input is disabled. Save with everything empty shows "Employee is empty.", "Start Date is empty.", "End Date is empty." and adds nothing. Dates filled but Employee blank still shows "Employee is empty." and is blocked. **Calculation** still fills the disabled Days (12/07 to 12/11 gives 5).
- UI note: values set only through the Wijmo grid object left Save disabled; real checkbox clicks enabled it.
- Not tested: a full valid Save (Employee and dates filled), the Status default, the effect on the six existing rows.
- Tenant change: IsAllowEmpty is now un-ticked for Employee, Start Date, End Date and IsReadonly ticked for Days on application 11578. Undo in Edit Unit and Save.

## Status default test (2026-12-04)
- Code check: `AppMasterDetailFormDataLoadBL` converts a DDL default with an Integer data type using ConvertValueToInt, so the default must be the numeric id, not the word.
- Leave Status ids from the dropdown on the entry form: Draft 1, Submitted 2, Approved 3, Rejected 4.
- Edit Unit, Status row, **DefaultValue** = `1` (typed in the cell), **Save**: "Saved Successfully".
- New entry form (+ Create): Status shows **Draft** (selected value 1). Not tested: saving the row, and whether existing rows change (they should not).
- Tenant change: Status DefaultValue = 1 on application 11578. Clear the cell and Save to undo.

## V101 prompt block applied and tested (2026-12-04)
- Migration `V101__AppBuilderTutorLessons3And4_xhu.sql` was applied at backend start to AppTenantTemplateDB, TenantDB_ACME3 and TenantDB_CGS (one script each). In TenantDB_ACME3 the Tutor row is Version 101, prompt length 22,609, marker present, tracked once in `_SchemaMigrations`.
- Restart note: the backend must be started with `ASPNETCORE_ENVIRONMENT=Development` and `ASPNETCORE_URLS=http://localhost:52740` (as launchSettings does). Without them it runs in Production on port 5000 against the PC3B server, which does not resolve here, and fails at startup.
- Test 1 (Lesson 3): "How do I make Employee a required field?" The Tutor gave one action per turn, plain text, "never click Remove", and walked Configuration, Data Model Design, pencil on the unit header, Edit Unit, un-tick IsAllowEmpty, Save. It ended by predicting the red asterisk and the message "Employee is empty." Matches the verified steps.
- Test 2 (Lesson 4, trap questions): "Can I type EndDate minus StartDate plus 1?" The Tutor said it saves but does not calculate and to use the DaysBetween button. "Where do I type the warning message?" It named the cut-off Warning Message column as a known issue and said a facilitator must set it. Matches V101.
- Seen: New Chat did not start a clean conversation in the second test (the earlier turns stayed in context). Not investigated.
- Not tested: the Status default answer, the Calculation button answer, learning-mode choices on a brand-new learner.

## What was changed in the tenant (test data)
- **Is Show Calculate Button** is now ticked on "Leave Request Management" (application 11578). Untick it and Save on the Data Model Design screen to undo.
- A formula `[EndDate_32529] - [StartDate_32528] + 1` was saved on the **Days** field of "Leave Request Management" (application 11578). The form layout was saved too, unchanged apart from the formula. Remove it from the Formula Builder if it should not stay.
- An unsaved row on Calculation Validation Flow was discarded with Refresh.
- **2026-12-03:** a Boolean Expression Error row (end date must be on or after start date, with its message) was saved on "Leave Request Management". Delete it with **Delete Formula** on Calculation Validation Flow, then Save, if it should not stay.
- No leave rows were added (the invalid Save was refused). The list still has 6 rows.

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
