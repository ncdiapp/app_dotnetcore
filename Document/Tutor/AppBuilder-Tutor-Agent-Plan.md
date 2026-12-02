# App Builder Tutor Agent and No-Code Onboarding Plan

**Status:** Product direction and implementation plan
**Updated:** 2026-11-30
**Audience:** Product, UX, App Builder, AI-agent, and onboarding teams

### Current implementation status

The first onboarding slice is now wired:

- Lessons 0–2 define the first 10-minute learner journey.
- Existing migration `V083__AppBuilderTutorAgent_xhu.sql` seeds the Explain/onboarding Tutor skill.
- My Application Editor includes an app-scoped Tutor panel using the shared agent chat host.
- Host context includes the current application, section, and first-course lesson state.
- `V098__AppBuilderTutorBehavior_xhu.sql` adds the guided-tutor interaction contract (renamed from V084 to fix a duplicate number).
- `V099__AppBuilderTutorVerifiedFacts_xhu.sql` corrects the prompt after the first walkthrough in a running app (2026-12-02): lesson order, confirmed menu and screen labels, and what the App Builder Agent really does.

**Verified 2026-12-02** (see [Verification-Lessons-0-2.md](./Verification-Lessons-0-2.md)): the Tutor runs end to end, the App Builder Agent builds the Lesson 2 data model, and the dropdown lists land in Entity List Of Value. **Not working yet:** the Tutor's explanation disappears when a question card appears, and the in-editor Tutor panel layout is unusable at 1600x900 (both frontend; recorded as open). **Not re-tested:** the Tutor after V099 is applied.

Deferred to the next slice: durable learner-progress storage, read-only platform verification tools, and confirmed delegation to `app-builder` / `app-configurator`.

## 1. Product outcome

App Builder is an AI-driven, no-code application platform for business users. In this plan, **no-code means no-vibe-coding**: a business user should be able to turn a business process into a working application without writing code, SQL, formulas by hand, API calls, or prompts that produce unreviewed code-like output.

The AI Tutor is the learning and adoption layer for that platform. It must act like a real tutor, not like a generic chatbot or an invisible automation script. It should:

- understand the learner’s goal, role, experience, current application, current screen, and progress;
- teach the smallest useful concept in plain business language;
- guide one meaningful action at a time;
- let the learner do the work in the product;
- observe the resulting App Builder state and verify the step;
- explain mistakes and recovery options without blame;
- adapt pace, examples, and difficulty to the learner;
- remember what the learner has completed and where they struggled;
- ask permission before making durable changes;
- make the learner more capable over time rather than dependent on the AI.

The target experience is:

Business goal -> onboarding and discovery -> guided learning path -> learner builds in App Builder -> Tutor observes and explains -> safe confirmation for assisted changes -> test -> publish.

## 2. What the source documents establish

The documentation review establishes these boundaries and dependencies:

| Area | Agreed direction | Implication for the Tutor |
|---|---|---|
| Application-level building | Managed app-builder agent | The Tutor teaches and invokes this capability only through explicit, confirmed actions. |
| My Application Editor | Hosts app-builder with application-scoped HostContext | The Tutor must know the open application id, section, and selected object. |
| Runtime form/search configuration | Separate, narrowed app-configurator agent | The Tutor must hand off to the correct runtime surface; Configurator is not the greenfield builder. |
| Form-data assistance | Separate transaction-form agent | Editing a live record is different from changing application configuration. |
| Agent platform | Shared Agent Engine, tool libraries, subscriptions, HITL, memory, vector retrieval | The Tutor should be a configured agent plus curriculum/knowledge, with a thin host UI and context hooks. |
| Durable writes | ask_user confirmation, then write and refresh | “Show me” and “do it for me” are explicit modes, never the default. |
| No-code agent builder | Domain experts can configure agents, tools, prompts, and versions without developers | This is an administrator capability and a possible advanced course; it is not the same as business-user app creation. |
| AI visibility | Use UserContext.IsAiConfigured as the cross-surface gate | Onboarding must detect and explain unavailable AI instead of showing a broken chat. |
| Existing UI | My Application Editor, Form Builder, SearchEditor, Workflow, Formula, Import Config, reports/views, menu settings | Lessons should teach existing surfaces and use the screen labels learners see. |

The Tutor is not a replacement for the App Builder, Configurator, or visual designers. It is the orchestration, explanation, practice, and verification layer over them.

## 3. Product principles

### 3.1 No-code means no-vibe-coding

No-vibe-coding means the user does not need to generate, read, debug, or maintain code-like output to build an application. The primary path uses visual configuration, structured fields, reusable choices, formulas through the Formula Engine, workflows, permissions, and supported integrations. The Tutor must not ask a business user to write code or generate code-like prompts as a workaround. If a capability is not yet no-vibe-coding, it must say so and offer a safe alternative or record a product gap.

### 3.2 Teach before automate

The Tutor may offer to perform a configuration step, but first explains what will change and why. For a beginner, the default sequence is:

Explain -> demonstrate -> learner tries -> verify -> remediate -> continue

### 3.3 Context beats generic answers

Every turn should use the current host context. “How do I add a field?” means something different in Data Model Design, a runtime form, and a form-data entry screen.

### 3.4 Small steps and visible progress

The Tutor should not unload an entire implementation plan into one response. It should show the current objective, current step, what success looks like, and the next action.

### 3.5 Safe, reversible, and inspectable

Read-only inspection is the default. Durable configuration changes require confirmation, show the proposed change, refresh the relevant UI after success, and provide an undo, reset, or recovery path where possible. Deletes, schema changes, and destructive imports require stronger confirmation.

### 3.6 Business language first

Use “the information your app stores” before “data model,” “list of choices” before “entity,” and “saved set of settings” before “config pack.” Teach the platform term only when it helps the learner navigate the UI.

## 4. Target users and journeys

### 4.1 Primary persona: business builder

This user understands a business process but is not a developer. They may be an operations manager, HR manager, quality manager, merchandiser, or department administrator. They need to create or improve an app while retaining control over business rules and data.

At onboarding, the Tutor should ask:

1. What process do you want to improve?
2. Who will use the app and what decisions do they make?
3. What information must be captured?
4. What should happen after someone submits it?
5. What is your experience with App Builder and similar tools?
6. Do you want to learn step by step, or start with an assisted draft?

### 4.2 Other personas

- New learner: needs the guided curriculum and frequent checks.
- Returning builder: needs a short diagnostic, resume point, and targeted help.
- Team collaborator: needs explanations of permissions, roles, ownership, and handoff.
- Tenant/application administrator: needs AI configuration, agent setup, governance, and no-code agent-authoring guidance.

### 4.3 Onboarding journey

Onboarding is a product flow, not just a welcome message:

| Stage | Learner outcome | Tutor responsibility |
|---|---|---|
| Welcome | Understand what App Builder can do | Set expectations: no code, guided learning, safe confirmations |
| Capability check | Know whether AI and access are available | Check IsAiConfigured, permissions, and application access; explain blockers |
| Goal discovery | Describe a real business process | Convert the description into users, records, screens, rules, and outcomes |
| Choose path | Select learning speed and starting point | Recommend Learn with me, Build with me, or Show me first |
| Create workspace | Have a safe application to work in | Create or select an app through confirmed app-builder actions |
| First win | Complete a tiny useful task | Guide the first data model/form and celebrate verified progress |
| Curriculum | Know the next lesson | Save progress, recommend the next step, and allow pause/resume |
| Publish readiness | Understand who can use the app | Verify configuration, permissions, test data, and unresolved gaps |

The first session should achieve a visible success within approximately 10 minutes: create an application, define one useful record type, and preview an entry form.

## 5. Learning model: from goal to application

The Tutor converts a business goal into a learning plan, not into an opaque generated app:

Business process -> people and permissions -> information to store -> forms and lists -> rules and calculations -> workflow and approvals -> reports/views -> menus and user experience -> test data and publish readiness.

Each plan contains the learner goal and vocabulary, recommended scope, roles and access assumptions, data models and fields, choice lists, forms and views, formulas and validation, workflows, permissions, test scenarios, and unresolved decisions. The Tutor must distinguish between a learner requirement, an AI suggestion, and an approved configuration decision.

## 6. Curriculum framework

The curriculum is modular. Leave Tracker remains the reference course because it exercises the core building blocks, but it is a teaching sample, not the product’s only target domain. The same lesson pattern must support HR, quality, purchasing, service requests, inventory, and simple PLM processes.

### Core course: Build your first business app

| Lesson | Learner capability | App Builder surface |
|---|---|---|
| 0. Welcome and orientation | Understand no-code building and the Tutor | Home/onboarding |
| 1. Describe the process | Identify users, records, decisions, and outcomes | Tutor planning workspace |
| 2. Create the application | Create/select an app and understand the editor | My Application Editor / app-builder |
| 3. Model information | Define a data model and fields | Data Model Design |
| 4. Add choices | Create reusable dropdown values | Entity List Of Value |
| 5. Build the entry form | Arrange fields, labels, required fields, and sections | Form Builder |
| 6. Add rules | Add formulas, defaults, and validation | Formula Engine / form configuration |
| 7. Build useful lists | Filter, search, sort, and choose columns | Report & View / SearchEditor |
| 8. Add a workflow | Define submission, review, approval, and outcome states | Workflow |
| 9. Set access and navigation | Decide who sees what and where users enter | Permissions / Menu Setting |
| 10. Test with real scenarios | Test happy path, errors, roles, and edge cases | Preview/runtime app |
| 11. Publish and improve | Confirm readiness and plan the next increment | Publish/readiness review |

Every lesson has the same shape:

1. Explain why the concept matters to the learner’s process.
2. Teach one concept in plain language.
3. Demonstrate in the real UI or a short visual explanation.
4. Ask the learner to perform one action.
5. Verify platform state.
6. Give feedback and correction if needed.
7. Ask for a short reflection or confidence check.
8. Save a checkpoint and offer the next choice.

Advanced modules should cover imports, reports, external APIs, integrations, multi-tenant considerations, reusable templates, and no-code agent administration. Keep them out of the first-run path.

## 7. What makes the AI behave like a real tutor

### 7.1 Tutor state

The Tutor needs explicit state, not only chat history:

    learner: experience, role, preferred pace, language
    application: application id and name
    learning: course, lesson, step, completed steps, confidence, attempts
    business plan: goal, approved decisions, open questions

Store durable progress in a tenant-safe progress model or supported agent memory. Do not rely on an in-memory session for progress that must survive a browser restart, device change, or handoff.

### 7.2 Conversation policy

- Ask one useful question at a time; do not interrogate the learner with a long form.
- Use the current screen label and selected object.
- Explain new terms in one sentence the first time.
- Give one primary next action and at most two alternatives.
- Ask the learner to predict or choose when that improves understanding.
- Never claim configuration succeeded without inspecting state or receiving a verified tool result.
- When the learner is stuck, explain first, offer a smaller step, then offer a demonstration, then offer confirmed assistance.
- When the learner makes a mistake, describe the observed difference, likely cause, and safest repair.
- Admit uncertainty and create a knowledge-gap record instead of inventing UI behavior.
- End a completed step with “You now have…” and a clear next choice.

### 7.3 Teaching modes

| Mode | Default use | Tutor behavior |
|---|---|---|
| Learn with me | New learner | Explain, ask, guide, and wait for the learner to act |
| Build with me | Returning learner | Short explanation, learner confirms intent, Tutor performs approved configuration |
| Show me first | Demonstration or recovery | Use a read-only preview or sandbox, narrate each decision, then return control |
| Explain this screen | On-demand help | Describe the current screen and suggest relevant lessons |

Build with me does not mean unrestricted automation. Durable writes still require ask_user, scoped application context, and a refresh/result summary.

### 7.4 Assessment and adaptation

Measure learning signals, not just task completion:

- Can the learner explain what the object is for?
- Can the learner choose the correct screen for the next change?
- Can the learner complete the step without the Tutor doing it?
- Does the learner recognize a validation or permission problem?
- Did the learner ask for the same concept repeatedly?

Use these signals to repeat, simplify, accelerate, or recommend a prerequisite lesson. Do not score business judgment as wrong when multiple valid designs exist.

## 8. Agent and UI architecture

### 8.1 Agent responsibilities

    Tutor Agent
      - curriculum, explanations, questions, memory, verification, recovery
      - read-only inspection by default
      - confirmed delegation to worker agents

    app-builder
      - application-level create/list/update operations
      - data models, entities, views, workflows, menus, imports, app configuration
      - hosted in My Application Editor and existing builder entry points

    app-configurator
      - narrow runtime form/search configuration
      - current binding and related configuration only
      - no greenfield application creation or cross-application changes

    app-transaction-form-agent
      - form-data assistance for the currently open record
      - not application metadata configuration

The Tutor must call a worker only when the task matches that worker’s scope. It must not bypass scope by subscribing every platform tool to the Tutor.

### 8.2 Host context

The host sends context on every turn:

    surface: myApplicationEditor
    mode: tutor
    application id and name
    current section and section id
    selected object, when available
    current course, lesson, and step

The server must force or validate application-scoped identifiers from HostContext. A user prompt must not redirect a write to another application.

### 8.3 Entry points

Implement consistent Tutor entry points:

- onboarding welcome and goal discovery;
- persistent Tutor button or side panel in the main App Builder experience;
- Assistant tab in My Application Editor, using the existing app-builder host design;
- contextual Tutor tab in Form Builder/SearchEditor where the relevant agent is available;
- lesson resume card on the application home page.

The Tutor UI should support welcome cards, progress, current objective, quick replies, tool activity, source/lesson references, and a clear distinction between “I explained,” “you completed,” and “the assistant changed.”

## 9. Knowledge and curriculum content

The knowledge base is the critical product asset. It must contain end-user content, not only developer design notes.

Required content:

- screen guides for My Application Editor, Data Model Design, Entity List Of Value, Form Builder, Formula, Report & View, Workflow, Menu Setting, permissions, and readiness;
- plain-language glossary using UI labels;
- task guides with prerequisites, numbered actions, expected results, recovery, and screenshots where useful;
- curriculum lessons with structured metadata;
- capability matrix showing what each agent can and cannot do;
- known limitations and not-yet-implemented alternatives;
- worked examples for different business domains;
- accessibility, localization, and terminology guidance;
- knowledge-gap and UI-change log.

Recommended lesson metadata:

    id: lesson-03-data-model
    title: Create the information your app stores
    level: beginner
    prerequisites: [lesson-02-create-application]
    surfaces: [myApplicationEditor, dataModelDesign]
    concepts: [data model, field, choice list]
    goal: Create the first business record type
    successChecks:
      - a data model exists in the current application
      - required fields are present with the intended types
    recovery: reset-to-start-checkpoint
    nextLesson: lesson-04-choice-lists

Use existing documents as source material, then rewrite them for business users. Do not expose internal names such as HITL, DTO, SQL, or SaaSApplicationId unless the learner is in an administrator course.

## 10. Checkpoints, verification, and recovery

Each guided lesson must have a start state, end state, observable success checks, common incorrect states, recovery instructions, a reset or safe repair path, and a learner-facing summary.

Config packs may support snapshots, reset, and skip-ahead, but this must be verified in a sandbox or dedicated learning application before being presented as safe. A checkpoint is not successful merely because the agent returned a success message; it must be checked against current platform state.

Verification should prefer read-only tools and structured results:

    ok: true
    lesson: lesson-03-data-model
    step: 3.2
    checks:
      - data_model_exists: passed
      - required_field_Employee: passed
      - required_field_StartDate: failed
    next: Add Start date as a required date field.

When the learner wants to abandon or restart, preserve the original state when possible and explain what will be reset. Never silently overwrite a production application.

## 11. Safety, permissions, and governance

- Hide Tutor/AI controls when IsAiConfigured is false; show a helpful configuration message in an administrator flow.
- Use the learner’s existing tenant and application permissions. The Tutor cannot grant itself access.
- Read-only inspection is the default.
- Every durable write has a proposed-change summary and ask_user confirmation.
- Destructive deletes, schema changes, physical-column changes, and broad imports require explicit, stronger confirmation.
- Prefer soft hide/deactivate when the learner says “remove this field from the form.”
- Keep an audit trail of Tutor-assisted changes, actor, application, confirmation, and result.
- Separate learning/sandbox apps from production apps. Recommend a learning app for new users.
- Redact secrets and never expose tool configuration or API keys through retrieval or chat.
- Respect tenant boundaries, user identity, language, and data access policy.
- Offer human escalation or admin handoff for unsupported or high-risk changes.

## 12. Delivery roadmap

### Phase 0 — Product and content foundation

1. Confirm the App Builder capability map from the source documents and running UI.
2. Define learner state, progress, lesson metadata, and knowledge-gap format.
3. Create onboarding information architecture and first-run wireframes.
4. Create first end-user lessons and glossary; mark every unverified instruction.
5. Create a reference learning application, initially Leave Tracker, using app-builder and existing configuration agents.
6. Capture verified start/end checkpoints and acceptance scenarios.

### Phase 1 — Onboarding and Explain mode

1. Seed the Tutor skill and prompt with explicit tutor behavior.
2. Add IsAiConfigured handling and a useful unavailable-AI state.
3. Add welcome, goal discovery, recommended learning path, and resume state.
4. Add Tutor entry point and SharedAgentChat integration.
5. Add application/screen HostContext.
6. Add knowledge retrieval or curated skill context with source/lesson references.
7. Test Tutor responses against a golden set of business-user questions.

### Phase 2 — Guide mode and verification

1. Implement the lesson runner and durable progress.
2. Add one-step guidance, quick replies, confidence checks, and adaptive remediation.
3. Add read-only platform inspection and structured success checks.
4. Add contextual screen hooks for Data Model Design, Form Builder, SearchEditor, and Workflow.
5. Add checkpoint reset/recovery in a safe learning application.
6. Validate with non-technical users building the reference application.

### Phase 3 — Confirmed assisted building

1. Add confirmed delegation to app-builder for application-level changes.
2. Add the correct handoff to app-configurator for runtime form/search configuration.
3. Show proposed changes, confirmation, structured results, and refresh behavior.
4. Add show-me-first previews and sandbox execution.
5. Add audit history, knowledge-gap reporting, and admin review.

### Phase 4 — Scale the no-code learning platform

1. Add reusable business-process templates and domain-specific courses.
2. Add localization and accessibility support.
3. Add team collaboration, handoff, and role-specific paths.
4. Add advanced courses for imports, integrations, reports, and no-code agent administration.
5. Improve retrieval, analytics, cost controls, and distributed session/progress storage.

## 13. Acceptance criteria

### Learner experience

- A first-time business user can start without knowing App Builder terminology.
- The learner can describe a real process and receive a comprehensible, editable learning path.
- The learner reaches a visible first success within the first session.
- Every lesson has a goal, one-step action, verification, recovery, and next choice.
- The Tutor remembers progress after leaving and returning.
- The learner can choose guided, assisted, or demonstration mode.

### Tutor quality

- The Tutor uses current screen/application context.
- It does not invent unsupported UI steps or claim unverified success.
- It explains the reason behind configuration choices.
- It adapts after repeated failure or confusion.
- It can say “I do not know,” record a knowledge gap, and offer a safe next step.
- It distinguishes learner work from AI-assisted changes.

### Platform safety

- No durable application change happens without confirmation.
- Writes are scoped to the current tenant and application.
- Destructive operations have stronger confirmation and audit records.
- Production users are not silently moved into a risky sandbox or vice versa.
- The Tutor never requires or generates code-like output on the primary business-user path.

### Technical verification

- Seed migration creates the Tutor skill and does not overwrite administrator-edited prompts on rerun.
- HostContext is available on every supported entry point.
- app-builder, app-configurator, and form-data agent boundaries are tested.
- Read-only verification checks actual state and refreshes the relevant UI after confirmed writes.
- Golden conversations, Playwright flows, checkpoint diffs, safety tests, and usability tests pass.

## 14. Success metrics

Track outcomes rather than chat volume:

- onboarding completion rate;
- time to first verified app artifact;
- percentage of learners completing the first course;
- independent completion rate versus AI-assisted completion rate;
- number of retries and recovery events per lesson;
- repeated-question and knowledge-gap rate;
- successful publish/readiness rate;
- learner confidence before and after a lesson;
- unsafe or unconfirmed write attempts blocked;
- Tutor answer accuracy and unsupported-instruction rate;
- time for an administrator to resolve a knowledge gap.

## 15. Initial decisions and open items

### Decisions for this plan

- The primary outcome is a no-code, no-vibe-coding business-user platform, not a chatbot demo.
- The Tutor defaults to teaching and verification; automation is opt-in and confirmed.
- Leave Tracker is the initial reference course, with reusable lesson structure for other domains.
- My Application Editor uses the managed app-builder agent; runtime Form/Search uses app-configurator.
- The Tutor is a separate learning/orchestration layer and does not replace worker agents.
- English is the first verified course language; localization is planned from the content model rather than hard-coded into prompts.

### Resolve before implementation is called complete

1. Verify all lesson steps in a running tenant; remove or clearly mark source-code-only assumptions.
2. Choose durable progress: supported agent memory versus AppTutorProgress.
3. Confirm sandbox/learning-application reset and config-pack behavior.
4. Finalize onboarding entry point and application creation permissions.
5. Confirm screen hooks and section identifiers for HostContext.
6. Select the Tutor model, token budget, latency target, and fallback behavior.
7. Define the human escalation path for unsupported business requirements.

## 16. Reference documents

- Document/AgentDesign/MyApplicationEditor-AiAgent-Design.md
- Document/AgentDesign/AppConfigurator-AiAgent-Design.md
- Document/AgentDesign/NoCodingAgent-PRD.md
- Document/AgentDesign/NoCodingAgent-Architecture.md
- Document/AgentDesign/AgentBuilderSpecialist-Design.md
- Document/AgentDesign/SharedAgentEngine-Architecture.md
- Document/AgentDesign/SharedAgentEngine-Memory-Architecture.md
- Document/AgentDesign/SharedAgentEngine-VectorStore-Architecture.md
- Document/Tutor/Glossary.md
- Document/Tutor/Lesson-00-Welcome-and-Orientation.md
- Document/Tutor/Lesson-01-Describe-the-Process.md
- Document/Tutor/Lesson-02-Data-Model.md
- Document/Tutor/LeaveTracker-PRD.md
