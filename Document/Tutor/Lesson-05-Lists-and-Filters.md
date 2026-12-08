# Lesson 5: Make lists you can filter (Pending Approval)

Status: DRAFT v0.1. Steps in Parts A to D were done in a running app on 2026-12-04 (see [Verification-Lessons-5-7.md](./Verification-Lessons-5-7.md)). Steps marked **(not verified)** were not tried.

## Goal
Add a **Status** filter to the Leave Request list, so a manager can pick **Submitted** and see only the requests waiting for a decision. Also show a friendly column title. You will not write code.

## What you need first
- Lessons 2 to 4 done: the data model "Leave Request Management" exists and has sample rows.
- Permission to edit the application.

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Ideas in 60 seconds
- A **list** (the platform calls it a **Report & View**) is the screen that shows many requests in a table, with filters on top.
- The App Builder agent already made one list for you. This lesson improves it.
- A **filter** is a box above the table. You choose a value, click **Search**, and only matching rows stay.
- A dropdown filter needs an **Entity List of Value**: the list of choices (here Leave Status: Draft, Submitted, Approved, Rejected).

## Steps

### Part A: Open the list editor
1. **Open the setup screen.** Open **My Applications**, point at the **My Leave Tracker** card and click **Configuration**. (Never click **Remove**.)
2. **Open Report & View.** In the left menu click **Report & View**. A page titled **Report List:** shows one row, "Leave Request Management" (type Management). The agent created it. The toolbar has Refresh, Create, Import, Edit, Delete and Filter. Never click **Delete**.
3. **Open the editor.** Click the pencil icon at the start of the row. A screen titled **Report & View Editor** opens. It shows Report Name, Description, Default View and Dataset. Two screen tabs inside the editor (not browser tabs or platform tabs): **Filters** and **Report Views**. The toolbar has Refresh, Save, Advanced Options, Save As, Create DDL Entity, API Settings, Add To Main Menu and Test Run.

### Part B: Add a Status filter
4. **Add the filter row.** On the **Filters** tab click **Add Filter**. A **Field List** window lists the fields with their types. Click **StatusId**, then **Ok**. A row appears with Control Type **TextBox** and Operation **Equals**. A text box is not what you want for Status.
5. **Make it a dropdown.** Click the **Control Type** cell and choose **DDL** (not SearchAbleDDL or MultiSelectDDL). A small magnifier appears in the **Entity List of Value** cell.
6. **Choose the list of choices.** Click the magnifier. A **Datasource Selector** window opens with a long list of entity names. Some names appear more than once because other applications use them. Scroll to **Leave Status**, click it, then click **OK**.
7. **Give it a friendly name.** Double-click the **Display Name** cell (it says StatusId), type `Status` and press Enter.
8. **Save.** Click **Save** at the top. The message is "Saved".

### Part C: Try the filter
9. **Open the list.** In the left menu go to My Leave Tracker, then Leave Request Management. If the list was already open, close that platform tab and open it again so it picks up the change.
10. **Use the filter.** Above the table you now see **Status**, a "=" box and a dropdown that says "Select Status". Choose **Submitted** and click **Search**. Two rows remain in the sample data (Charlie Brown and Fiona Gallagher). Click **Clear** to see all rows again.

### Part D: Friendly column titles
11. **Open the column settings.** Go back to the Report & View Editor and open the **Report Views** tab. Click the view "Leave Request Management". Scroll down to **View Fields**: a table with Sort, Field Name, Display, Control Type, Entity, IsFilterByCurrentUser, IsVisible, IsGroupBy, OrderByLevel and more.
12. **Rename a title.** Double-click the **Display** cell of **StatusId**, type `Status`, press Enter. Click **Save** on the view, then **Save** at the top (both say "Saved").
13. **Check.** Reopen the list. The column title now says **Status** instead of StatusId. LeaveTypeId keeps its internal name unless you rename it the same way.

### Part E: Ideas that were not tried
14. **(not verified)** A separate "Pending Approval" list: **Save As** copies the list; a default value of Submitted on the filter could pre-select it. The toolbar buttons exist, but neither was tried.
15. **(not verified)** "My Requests" (only my own): the view field table has an **IsFilterByCurrentUser** column, but Employee is a free-text name, not a link to a user, so it is unclear what it would match.
16. **(not verified)** **Add To Main Menu** and **Test Run** are in the editor toolbar; they were seen but not clicked. The agent already added a menu entry in Lesson 2.

## Check yourself
- [ ] You reached "Report & View Editor".
- [ ] The Status filter is a dropdown showing Draft, Submitted, Approved, Rejected.
- [ ] Choosing Submitted and clicking Search shows only Submitted requests.
- [ ] The column title says Status.

## Common mistakes
- **Leaving the filter as TextBox.** You would have to type an id. Choose DDL and a list.
- **Picking the wrong list with the same name.** Several entities can share a name. Pick "Leave Status".
- **Expecting the open list to change by itself.** Close and reopen the list platform tab.
- **Clicking Delete on the Report List.** It removes the list.
- **Typing the address of a page into the browser.** Open lists and forms from the menu or platform tabs. A typed address can lose your session and show an error.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step.

## Open questions for the reviewer
1. Why does the Datasource Selector show many duplicate names, and can it show only this application's lists?
2. Can the learner see the list of choices before picking, to avoid the wrong "Leave Status"?
3. Does Save As plus a default filter value give a clean "Pending Approval" list?
4. What does IsFilterByCurrentUser match when the table has no user column?
