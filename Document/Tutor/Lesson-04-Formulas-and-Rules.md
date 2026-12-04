# Lesson 4: Add a formula and a rule (Days and the date check)

Status: DRAFT v0.2 (2026-12-03). The Days problem from 2026-12-02 is solved: date minus date never gave a number, and the fix is the **DaysBetween** function. Days was checked on the real entry form with the **Calculation** button (12/24 to 12/31 gives 8, 12/24 to 01/02/2027 gives 10, a blank date gives 1). The **date check (Part C) is not verified in the app yet**. See [Verification-Lessons-3-4.md](./Verification-Lessons-3-4.md) for the original test.

## Goal
Make **Days** fill in by itself from the start and end dates, and block an end date that is before the start date. You will not write code.

## What you need first
- Lesson 3 done: you can open **Flex Form Design: Leave Request Management** and use **Run Test**.

## Ideas in 60 seconds
- A **formula** is a small rule that fills in one field from others, for example Days from the two dates.
- A **validation** is a rule that stops a bad entry and shows a message.
- The platform has two places for rules. The **Formula box on a field** is the friendlier one. The **Calculation Validation Flow** screen is a table that lists every rule, but it shows internal field names such as `[Id_32525]`, which is hard for a beginner.

## Steps

### Part A: Open the Formula Builder (verified)
1. **Open the form designer.** From the setup screen open **Data Model Design**, pencil icon on **Leave Request Management**, **Edit**, then **Editing Form Design** (the same path as Lesson 3).
2. **Select the Days field** on the canvas. The **Field Setting** panel shows Control Type **Numeric** and a **Formula** box that contains only "=".
3. **Open the builder.** Click the Formula box (or the **X¹** button beside it). A window called **Formula Builder** opens.
4. **Read the window.**
   - At the top: the field being filled, for example `[Days_32530] =`, and a mode list that says **fx Expression**.
   - Under **Root Level Field Variables**: one button per field, such as `[StartDate_32528]` and `[EndDate_32529]`. The number after each name is internal and differs between data models.
   - Under **Operators and Functions**: `+ - * / ( ) == != > < >= <= && || ! : true false` and a few functions (IsNullOrEmpty, IsDateHasValue, ConvertValueToDate, ConvertValueToInt, ConvertValueToDecimal, **DaysBetween**, and three JSON helpers).
   - **DaysBetween(end, start)** is the date-difference function: it gives the number of days from start to end.

### Part B: Build the Days formula (verified 2026-12-03)
5. **Click the buttons in order:** `DaysBetween`, then `(`, `[EndDate_...]`, a comma, `[StartDate_...]`, `)`, then `+`, then type `1`. The box reads `DaysBetween([EndDate_32529], [StartDate_32528]) + 1`. Do not use `[EndDate] - [StartDate]`: date minus date does not give a number.
6. **Click Save** in the Formula Builder window. The formula now appears in the Formula box on the field.
7. **Save the form and preview.** Click **Run Test**. Choose **Save & Preview**. Messages appear: "Transaction Unit []: Formula Saved Successfully", "Form saved successfully".
8. **Try it on the real entry form, not Form Preview.** Form Preview does not run formulas. Open the entry form (left menu, My Leave Tracker, Leave Request Management, + Create, or edit a row), enter a start date of 12/01/2026 and an end date of 12/05/2026, then click **Calculation**. Days shows 5. The button must be turned on first (see "Calculate button test" below).
   - A blank start or end date gives 1, because an empty date counts as no days.

### Part C: The date check (not verified)
9. **(not verified)** Add a rule that blocks an end date before the start date and shows "End date must be on or after the start date". The candidate place is the **Calculation Validation Flow** screen (**Add Formula** adds a row with Operation Type, Assign To Field, Expression, Function Type, Condition Field, Condition Toggle). The Operation Type choices were not opened.

## Check yourself
- [ ] You opened the Formula Builder and found the field buttons and the operators.
- [ ] The Days formula is saved (you saw "Formula Saved Successfully").
- [ ] Days shows 5 for 12/01 to 12/05 after you click **Calculation** on the real entry form.

## Common mistakes
- **Reading the numbers in the field names.** `[StartDate_32528]` is the Start Date field. Click the button instead of typing the name.
- **Adding a row on Calculation Validation Flow and leaving.** Use **Refresh** to throw an unsaved row away.
- **Subtracting dates.** `[EndDate] - [StartDate] + 1` saves without error but never gives a number of days. Use DaysBetween.
- **Testing in Form Preview.** It does not run formulas. Use the real entry form and the Calculation button.

## Calculate button test (2026-12-02, follow-up)
- **Is Show Calculate Button** is in Main Properties on the **Data Model Design** screen of the builder. Tick it and click **Save** (the toolbar Save on that screen).
- **Form Preview (Run Test) never shows the buttons**, not even Save, so it cannot be used to test this.
- The **real entry form** does show the button, labelled **Calculation** (purple, next to Save and Refresh). Reach it from the left menu: **My Leave Tracker**, then **Leave Request Management**, then **+ Create**.
- Re-tested 2026-12-03 with the DaysBetween formula: clicking **Calculation** fills Days (12/24 to 12/31 gives 8). The earlier result of 0 came from the formula `[EndDate] - [StartDate] + 1`, not from the button.

## Open questions for the reviewer
1. **Which Operation Type blocks an end date before the start date?** Boolean Expression (Error) is the candidate: an expression such as `[EndDate_32529] >= [StartDate_32528]` that must be true, with the message "End date must be on or after the start date". It passes in unit tests (a blank date does not fire it) but has **not been tried in the app**. An Error rule that cannot be evaluated blocks the save.
2. Does Status default to Draft, and where is the default set?
3. The Days formula is left saved on application 11578 (now `DaysBetween([EndDate_32529], [StartDate_32528]) + 1`). Keep or remove it?
