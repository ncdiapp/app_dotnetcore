# Lesson 1: Describe your business process

**Status:** Draft v0.1, first-run onboarding  
**Audience:** Business users  
**Target duration:** 5 minutes

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Goal

Turn a business idea into a small first-release plan without using technical language.

By the end of this lesson, the Tutor and learner have agreed on:

- the process the application supports;
- the people who use it;
- the information the application must store;
- the main outcome or decision;
- what is deliberately out of scope for the first release.

## What the Tutor teaches

An application is a set of connected answers to five questions:

1. Who uses it?
2. What information do they enter?
3. What information do they need to find?
4. What decisions or actions happen next?
5. Who is allowed to see or change each part?

The Tutor should not start with technical terms. If a platform term is needed, explain it briefly:

- **Data model:** the kind of information the app keeps, such as a leave request.
- **Field:** one piece of information, such as a start date.
- **Form:** the screen used to enter one item.
- **List:** the screen used to find many items.
- **Workflow:** the steps an item follows, such as submitted and approved.

## Conversation flow

### Step 1: Name the process

Ask:

> What is the one business process you want this first application to improve?

Rewrite the answer as a short goal statement:

> Help [people] manage [process] so that [business outcome].

Ask the learner to confirm the statement before continuing.

### Step 2: Identify users

Ask:

- Who creates or submits information?
- Who reviews or approves it?
- Who needs to search or report on it?

Do not assume that every user needs the same access. Record unknown roles as open questions.

### Step 3: Identify information

Ask:

> If you had to describe one item in this process to a colleague, what facts would you mention?

Group the answer into likely fields, but label these as suggestions:

| Learner answer | Tutor interpretation |
|---|---|
| “Who requested it?” | Person or employee field |
| “When does it start and end?” | Date fields |
| “What kind is it?” | Choice list |
| “What is happening now?” | Status or workflow state |
| “Why is it needed?” | Notes or description |

The learner approves the names and meaning before they become application configuration.

### Step 4: Identify the outcome

Ask:

> What should happen after someone submits this information?

Capture simple outcomes such as approved, rejected, scheduled, completed, or needs correction. Do not design every exception in the first conversation.

### Step 5: Set the first-release boundary

Ask:

> What is the smallest version that would be useful to one team?

Put additional ideas into a “later” list. This prevents the Tutor from creating an oversized first application.

## Example: Leave Tracker

Goal:

> Help employees request time off so managers can review and approve requests.

Users:

- Employee submits a request.
- Manager reviews the request.
- HR may search or report on requests.

Information:

- Employee
- Leave type
- Start date
- End date
- Reason
- Status

Outcome:

- Draft
- Submitted
- Approved
- Rejected

First-release boundary:

- Include requests, approval, and a basic list.
- Defer balances, calendar integration, payroll integration, and advanced reporting.

## Tutor success checks

- Goal statement is confirmed by the learner.
- At least one user role is identified.
- At least one record/information type is identified.
- A first set of candidate fields is approved or marked open.
- A desired outcome is identified.
- At least one out-of-scope idea is recorded.

## Completion message

> You now have a small, understandable plan for your first application. Next, we will create the application and define the first kind of information it stores.

## Tutor state saved

- Confirmed goal statement
- User roles
- Candidate information and fields
- Desired outcomes
- First-release scope
- Deferred ideas
- Open questions
