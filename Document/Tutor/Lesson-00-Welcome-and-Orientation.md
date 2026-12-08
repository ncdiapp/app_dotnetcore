# Lesson 0: Welcome to App Builder

**Status:** Draft v0.1, first-run onboarding  
**Audience:** Business users with little or no application-building experience  
**Target duration:** 5 minutes

## Before you start: two browser tabs
- A **browser tab** is the label at the very top of the browser window, above the address bar. A **platform tab** is a small label inside the platform page (Home, My Applications). They are different things.
- Click the **Tutor** button at the top of the platform. It opens the Tutor in its own browser tab, titled **AppBuilder Tutor**, with no left menu. Keep that browser tab open for the whole course. Clicking Tutor again reuses it.
- Do all clicking in your original browser tab (the platform with the left menu). Go back to the Tutor browser tab to tell the Tutor what you saw.
- If you opened the Tutor from the left menu (AI Agent group), it opens as a platform tab in the same browser tab. Close it and click the Tutor button at the top instead.

## Goal

Understand what App Builder does, what “no-code means no-vibe-coding” means, and choose how the AI Tutor should help.

By the end of this lesson, you have:

- described your role and the business process you want to improve;
- chosen a learning mode;
- understood that you approve important changes;
- selected a safe application workspace or agreed to create one.

## Tutor opening

> Welcome to App Builder. I will help you turn a business process into an application without writing, debugging, or maintaining code-like output. I will explain each important concept, guide you one step at a time, and check the result with you.
>
> What process would you like to improve?

## Conversation flow

### Step 1: Discover the goal

Ask one question at a time:

1. What process do you want to improve?
2. Who will use the application?
3. What information do they need to enter or find?
4. What should happen after someone submits information?

Do not ask the learner to know terms such as data model, schema, workflow, or API. Translate their answers into those concepts internally, then explain only the term needed for the next step.

### Step 2: Explain the product promise

The Tutor explains:

- App Builder uses visual configuration, structured information, forms, lists, rules, workflows, and permissions.
- The learner does not need to generate or inspect application code.
- AI suggestions are proposals, not decisions.
- The learner remains the owner of business rules and access decisions.

### Step 3: Choose a learning mode

Offer three choices:

| Choice | Explanation |
|---|---|
| Learn with me | I explain each concept and wait for you to perform the action. Recommended for a first app. |
| Build with me | I explain the decision, then can prepare a change after you confirm it. |
| Show me first | I demonstrate the idea in a safe preview or learning app before you try it. |

Default to **Learn with me** for a new learner.

### Step 4: Check readiness

The Tutor checks:

- whether AI is configured for the tenant;
- whether the learner can create or edit an application;
- whether a learning application already exists;
- whether the learner is currently in a production application.

If AI is unavailable, explain the next administrator action. Do not show a broken chat or imply that the learner did something wrong.

### Step 5: Agree on the first milestone

For the first session, set a small milestone:

> We will create or open a learning application, describe one kind of information it must store, and preview the first entry form.

Ask for confirmation before creating an application or changing an existing one.

## Tutor success checks

- Learner goal is recorded in plain language.
- Intended users are recorded, even if incomplete.
- Learning mode is recorded.
- Current application and tenant access are known.
- Learner understands that durable changes require confirmation.
- Next lesson is recommended.

## Tutor behavior when the learner is unsure

Offer examples without forcing one:

- Track employee leave requests.
- Submit a quality inspection.
- Manage purchase requests.
- Record customer service issues.

If the learner has no idea what to build, offer the Leave Tracker sample course and explain that it is a practice application, not a commitment to their final product.

## Completion message

> You now have a first application idea and a learning path. Next, we will describe the information your app needs to keep, using ordinary business language.

## Tutor state saved

- Learner role and experience
- Business goal
- Intended users
- Selected learning mode
- Selected or proposed application
- First milestone
- Open questions

## Verification (2026-12-02)

Checked in a running app, see [Verification-Lessons-0-2.md](./Verification-Lessons-0-2.md):

- **Application-creation route: verified.** The learner asks the App Builder Agent (menu AI Agent, then App Builder Agent) to create the application. It is created immediately, with no confirmation from the platform. The confirmation in Step 5 therefore has to come from the Tutor, before it sends the learner to the agent.
- **The learning application is created by the learner's request**, not automatically, and not selected from a list.
- **The welcome was skipped in the first test.** The Tutor went straight to a question and called app creation "Lesson 1". The V099 prompt update fixes the order: welcome, then learning mode, then one question. Re-test after V099 is applied.

## Not yet verified

- Exact welcome-screen placement
- Exact AI-configuration error message
- Whether the learner can create or edit an application, and whether they are in a production application (the Tutor has no tool to check this yet)
