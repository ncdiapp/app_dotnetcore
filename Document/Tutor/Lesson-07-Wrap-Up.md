# Lesson 7: Wrap up and what to build next

Status: DRAFT v0.1. The review in Part A comes from Lessons 2 to 6. Part B lists what was looked at on 2026-12-04 and what was **not** verified (see [Verification-Lessons-5-7.md](./Verification-Lessons-5-7.md)). This lesson has few new clicks on purpose: permissions are not verified.

## Goal
Review what you built, know its limits, find out where menus, reports and permissions live, and pick a next project. You will not write code.

## What you need first
- Lessons 1 to 6 done (or at least Lessons 2 to 5).

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Part A: What your Leave Tracker can do now
| Lesson | What you built | Checked in the app |
|---|---|---|
| 1 | A written description of the process | n/a |
| 2 | Application "My Leave Tracker", data model "Leave Request Management", Leave Type and Leave Status lists | yes |
| 3 | Required fields (Employee, Start Date, End Date), Days read-only, Status defaults to Draft | yes |
| 4 | Days filled by DaysBetween, a date check with a message | yes, with one known problem (the message column is cut off) |
| 5 | A Status filter and a friendly Status column title | yes |
| 6 | Approve or reject by changing Status and adding a comment | yes |

Say clearly what it does not do: no automatic approval steps, no email, no balances, no weekend or holiday handling, and anyone with access can change Status.

## Part B: Where to look next
Do these as **look only**. Do not change anything you do not understand.
1. **Menu.** The agent already added a menu entry for the list. In the Report & View Editor the toolbar has **Add To Main Menu**. It was seen, not clicked.
2. **Reports.** In the left menu there is **Report Management**. In Report & View, the **Create** button offers **Regular Report** and **Eshop Category Search**. Neither was tried.
3. **Permissions (who sees what): not verified.** In the test, **Application Properties** only holds the name, sort order and description. The data model's Edit Unit table has a **Security** column (seen, not changed). The app has administrator screens for users and company security, but they were not reached from a normal learner menu in the test. Tell learners: ask your administrator, and do not edit system pages.
4. **System Setting is not for learners.** The **Settings** card under My Applications ("Company and System Settings") opens a long list of system keys and tokens. Do not open or edit it while learning.

## Part C: Pick your next project
Offer three small ideas, each reusing what the learner knows:
- **Expense claims:** amount, category, receipt, Draft to Approved. Same pattern as leave.
- **Equipment checkout:** item, borrower, due date, Returned status, a late check with a date rule.
- **Visitor log:** name, host, time in, time out, a duration formula.
Ask the learner which one they want and start again at Lesson 1 (describe the process).

## Check yourself
- [ ] You can list the six things the Leave Tracker does.
- [ ] You can name two things it does not do.
- [ ] You know who to ask about permissions.

## Common mistakes
- **Promising permissions or workflow steps that were not checked.** Say "not verified" and ask the product owner.
- **Opening System Setting and editing a value.** It holds system keys.

## If you are stuck
Say "I am stuck" and the tutor will give one smaller step.

## Open questions for the reviewer
1. Where does a company administrator give a manager role more rights, and how would a learner see it? Needs a walk-through with an admin account.
2. Do Add To Main Menu and Regular Report work for a beginner, and what do they ask?
3. Should the wrap-up include a short reset step (delete practice data), and which screens support it safely?
