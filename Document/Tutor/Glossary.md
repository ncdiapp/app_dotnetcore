# AppBuilder Glossary (plain language)

Status: DRAFT v0.2. Updated 2026-12-02 after a walkthrough in a running app (see [Verification-Lessons-0-2.md](./Verification-Lessons-0-2.md)). Terms marked **verified** were seen on screen. Terms marked **(not verified)** come from the source code or design docs only and need a human check before the tutor relies on them.

Rule for the tutor: use the **screen label** the learner sees, and explain it in one sentence the first time.

| Screen label / term | Plain-language meaning | Notes |
|---|---|---|
| **Browser tab** | A label at the very top of the browser window, above the address bar. The learner uses two: the **Tutor browser tab** (titled AppBuilder Tutor, opened by the Tutor button at the top of the platform, no left menu) and the **app browser tab** (the original one, with the left menu, where all clicking happens). | **Verified** in the app 2026-12-08. Always say "browser tab", never just "tab". |
| **Platform tab** | A small label inside the platform page under the top bar (Home, My Applications, AppBuilder Tutor). Opening a screen adds one; each has an x and a Close tab menu. | **Verified** in the app. Not a browser tab. |
| **Screen tab** | A tab inside one screen, such as Filters and Report Views in the Report & View Editor, or Chat and Tools in the Assistant. | **Verified**. Not a browser tab or platform tab. |
| **Application** | One complete app (for example "My Leave Tracker") that holds all its data models, lists, workflows and menus. | **Verified**: appears as a card on the My Applications page. |
| **My Applications** | The page that shows one card per application. | **Verified**: hovering a card shows **Open**, **Configuration** and **Remove**. Never click Remove while learning. (Not verified: how a first-time learner reaches this page.) |
| **My Application Editor** | The place where you set up and change an application (not where end users do their daily work). Opened with **Configuration** on the application card. | **Verified** left menu: Application Properties, Data Model Design, Data Model Template, Entity List Of Value, Report & View, Import Config. Database, Workflow and Menu Setting are **not** sections of this screen. The platform tab title can show another application's name because platform tabs are reused. |
| **Data Model Design** | The section where you define what information the app stores, for example a leave request and its fields. | **Verified**: buttons Refresh, Create, Import From Library. The grid groups models, for example under "1. Form Model", and shows ID, Name, Modified Date, Default Search, Folder Tree and more. |
| **Data Model** (also called **Transaction** in code and some screens) | One kind of record the app keeps, such as a leave request, with its fields and how it is laid out. | Teach "data model" first, then mention that some screens say "Transaction". The App Builder Agent chooses the name (for example "Leave Request Management"). |
| **Form Model** | A data model shown as a form for entering one record at a time (can have child rows under it, "master-detail"). | **Verified** as the group "1. Form Model". |
| **List Edit Model** | A data model that is edited as a table of rows. | Shown as "2. List Edit Model" (from source; not seen on screen). |
| **Excel Import Draft** | A data model created from an Excel file. | Shown as "3. Excel Import Draft" (from source). The Excel create option shows "not yet implemented" in the source (not clicked). |
| **Data Source** | Where the data is stored (a registered database). | The Create menu lets you pick one when more than one exists (from source). |
| **Default Search** | The list screen that opens by default for a data model. | Column in Data Model Design. **Verified**: the agent created one for the new data model. |
| **Folder Tree** | A tree-style navigation for browsing records. | Optional. Not used in Leave Tracker. |
| **Entity List Of Value** | A reusable list of choices, such as the values of a dropdown. | **Verified**: the page is headed "List of Value Management" and has Show All, Refresh, Create Simple List, Create From Database. Dropdown fields created by the agent appear here (Leave Type, Leave Status, type "Simple Value List"). Careful: here "Entity" means a list of choices, **not** a data model. |
| **Report & View** | Where saved searches, lists and views are built. | Section exists in the editor menu. Its contents are not verified. Planned for My Requests and Pending Approval. |
| **Import Config** | Load a prepared set of settings (a configuration pack) into the application. | Section exists. Its contents are not verified. Basis for lesson reset and skip-ahead. |
| **Workflow** | The steps a record goes through, for example Submitted then Approved. | Lesson 6. Not a section of My Application Editor. There is a separate **Workflow Automation** entry in the main menu (not opened in this test). |
| **App Builder Agent** | The AI chat that creates and changes whole applications: empty apps, data models, dropdown lists, screens. | **Verified**: menu **AI Agent** then **App Builder Agent**. Ignore near-duplicates such as "App Builder Agent --test". It creates an empty application straight away with no confirmation. For a data model it shows a **Schema Review: Approve Before Building** card first. It may add a navigation menu entry, a search view and sample rows unasked. |
| **Schema Review** | The card where the App Builder Agent shows the proposed table and columns and waits for your approval. | **Verified**: buttons **Approve - Build it** and **Reject - Change schema**. |
| **Assistant** | A builder chat on the right side of My Application Editor (screen tabs Chat and Tools). | **Verified** that it exists. Its starter text said "App Builder Agent --test". It is not the Tutor. Using it for lessons is not verified. |
| **Tutor** | The teaching chat. Explains, guides and checks; does not change your application. | **Verified**: opens from the Tutor button in the header, and from a Tutor button inside My Application Editor. |
| **Configurator** | The AI chat on a running form or search that adjusts its layout, formulas and columns. | Narrow by design: it cannot create new things from scratch (per the design doc). Not used in Lessons 0-2. |

## Terms to avoid or explain first
- *Schema, table, DTO, API, entity* (the developer sense). Say "list of fields" or "the data you store". The Schema Review card uses "schema" and "table", so explain it as "the plan for what will be stored".
- *Transaction* on its own. Say "data model (Transaction)".
- *HITL, config pack, SaaS application id*: internal. Say "the assistant will ask you to confirm" and "a saved set of settings".
