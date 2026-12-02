# Lesson 4: Add a formula and a rule (Days and the date check)

Status: DRAFT v0.1. The Formula Builder was opened and a formula was saved on 2026-12-02 (see [Verification-Lessons-3-4.md](./Verification-Lessons-3-4.md)). **The calculation did not produce a result in Form Preview**, so the end result of this lesson is not verified. Do not teach it as working until the open questions below are answered.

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
   - Under **Operators and Functions**: `+ - * / ( ) == != > < >= <= && || ! : true false` and a few functions (IsNullOrEmpty, IsDateHasValue, ConvertValueToDate, ConvertValueToInt, ConvertValueToDecimal, and three JSON helpers).
   - There is **no date-difference function** in the list.

### Part B: Build the Days formula (saved, result not verified)
5. **Click the buttons in order:** `[EndDate_...]`, then `-`, then `[StartDate_...]`, then `+`, then type `1`. The box reads `[EndDate_32529] - [StartDate_32528] + 1`.
6. **Click Save** in the Formula Builder window. The formula now appears in the Formula box on the field.
7. **Save the form and preview.** Click **Run Test**. Choose **Save & Preview**. Messages appear: "Transaction Unit []: Formula Saved Successfully", "Form saved successfully".
8. **Try it.** In Form Preview enter a start date of 12/01/2026 and an end date of 12/05/2026. The expected Days is 5.
   - **Observed in the test: Days stayed 0**, even after pressing Tab. Nothing in the screen explains why.

### Part C: The date check (not verified)
9. **(not verified)** Add a rule that blocks an end date before the start date and shows "End date must be on or after the start date". The candidate place is the **Calculation Validation Flow** screen (**Add Formula** adds a row with Operation Type, Assign To Field, Expression, Function Type, Condition Field, Condition Toggle). The Operation Type choices were not opened.

## Check yourself
- [ ] You opened the Formula Builder and found the field buttons and the operators.
- [ ] The Days formula is saved (you saw "Formula Saved Successfully").
- [ ] **(not verified)** Days shows 5 for 12/01 to 12/05.

## Common mistakes
- **Reading the numbers in the field names.** `[StartDate_32528]` is the Start Date field. Click the button instead of typing the name.
- **Adding a row on Calculation Validation Flow and leaving.** Use **Refresh** to throw an unsaved row away.
- **Assuming the formula ran.** In the test it saved but Days stayed 0.

## Calculate button test (2026-12-02, follow-up)
- **Is Show Calculate Button** is in Main Properties on the **Data Model Design** screen of the builder. Tick it and click **Save** (the toolbar Save on that screen).
- **Form Preview (Run Test) never shows the buttons**, not even Save, so it cannot be used to test this.
- The **real entry form** does show the button, labelled **Calculation** (purple, next to Save and Refresh). Reach it from the left menu: **My Leave Tracker**, then **Leave Request Management**, then **+ Create**.
- With start 12/01/2026 and end 12/05/2026, clicking **Calculation** (twice) left **Days at 0**. The click sent no request to the server. Nothing was reported on screen or in the server log.
- So the button is not what was missing. The date arithmetic itself is the main suspect.

## Open questions for the reviewer (these block the lesson)
1. **Why does Days stay 0 even with the Calculation button?** Remaining candidates:
   - Date minus date does not give a number in this expression language, and the list has no day-difference function.
   - The formula is attached to the field but the form does not run it for a Numeric field with this expression. A plain numeric test (for example `1 + 1`) was not tried.
   - Formulas may be meant to be created on the Calculation Validation Flow screen instead.
2. What is the supported way to get a number of days (a function, a conversion, or a different Operation Type)?
3. How do you show the message "End date must be on or after the start date"? Which Operation Type?
4. Does Status default to Draft, and where is the default set?
5. The test left the formula `[EndDate] - [StartDate] + 1` saved on the Days field of application 11578. Keep or remove it?
