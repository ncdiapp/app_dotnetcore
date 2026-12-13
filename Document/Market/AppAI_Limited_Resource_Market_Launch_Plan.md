# AppAI Application Builder

## Limited-Resource Market Launch Plan and Action List

**Based on:** [`AppAI_Go_To_Market_Strategy.md`](./AppAI_Go_To_Market_Strategy.md)

**Date:** 2026-12-13

**Planning assumption:** The existing AppAI platform and PLM import foundation are available for continued development. This plan launches a focused commercial offer; it does not complete every possible ERP, PLM, shopfloor, and platform capability.

## 1. Launch decision

Do not launch the entire application-builder vision at once.

Launch one productized offer:

> **AppAI Legacy PLM Migration Sprint**

Move one season or product category from Excel, Access, CSV, or an approved legacy-PLM export into a dedicated AppAI application with AI-assisted mapping, human approval, validation, and controlled publishing.

### First customer profile

- Mid-sized fashion brand or apparel manufacturer
- Uses Excel, Access, or an aging PLM
- Has a visible data-quality or workflow problem
- Has an ERP, supplier, costing, or product-development integration need
- Can provide sample data and a business owner for weekly validation

### First deployment model

Use a **dedicated single-tenant environment** for the first customers. Keep the multi-tenant architecture in the platform for future scale, but sell customer isolation, data ownership, exportability, and operational control.

### First data scope

Support only the highest-value objects:

- Styles
- Colorways
- Materials and trims
- BOMs
- Suppliers
- Costing
- Tech-pack files and images
- Approval status and history

Start with Excel/CSV and one approved database or PLM export path. Do not build connectors for every PLM vendor before customer demand is proven.

## 2. Minimum marketable product

The first release must complete this workflow:

```text
Customer export
    -> secure staging
    -> schema discovery
    -> AI mapping recommendation
    -> human review and approval
    -> validation and duplicate detection
    -> preview and difference report
    -> controlled import
    -> audit and migration report
    -> approved API or file publish
```

### Required capabilities

1. Dedicated customer deployment
2. Authentication and role-based access
3. Secure file upload and staging
4. Mapping configuration and versioning
5. AI-assisted mapping with confidence scores
6. Human approval of uncertain mappings
7. Required-field and reference validation
8. Idempotent import and retry handling
9. Import errors that users can correct and re-run
10. Audit history and source-to-target lineage
11. Backup and rollback procedure
12. Excel/CSV export and one initial external publishing path
13. A guided demo dataset
14. Basic operational monitoring and support process

### Not required for the first paid pilot

- Full generic app-builder marketing
- Every ERP connector
- Every PLM connector
- Full shopfloor application
- Full fashion grading, fit, and QC suite
- Mobile applications
- Marketplace or partner ecosystem
- Complete historical migration
- Fully self-service customer configuration
- Advanced agent marketplace
- Broad multi-tenant SaaS packaging

These remain roadmap items until a customer requires and funds them.

## 3. Lean team and resource estimate

### Minimum team for one paid pilot

| Role | Capacity | Responsibility |
|---|---:|---|
| Founder/product/sales | 1.0 FTE | Customer discovery, scope, demos, contracts, acceptance decisions |
| Senior full-stack engineer | 1.0 FTE | Platform hardening, deployment, application workflow |
| Data/integration engineer | 1.0 FTE | Import pipeline, mapping, validation, connectors, migration execution |
| QA/DevOps/security | 0.25–0.5 FTE | Test plan, release process, backup, monitoring, security checklist |
| Fashion PLM subject-matter expert | 0.25 FTE | Data definitions, workflow validation, customer training |
| **Total** | **3.5–3.75 FTE equivalent** | Minimum practical launch team |

The founder must be able to perform product management and initial sales. If that person is not available, add at least 0.5–1.0 FTE for product/customer success.

### Recommended team for two pilots and production readiness

Approximately **4.5–5.5 FTE equivalent**:

- 1 product/sales/customer lead
- 2 full-stack/platform engineers
- 1 data/integration engineer
- 0.5 QA/DevOps/security
- 0.25–0.5 fashion PLM specialist

### Effort estimate

- One focused demo and assessment flow: **3–5 person-months**
- One paid pilot: **6–10 additional person-months**
- Two pilots plus a reusable production package: **12–18 person-months total**

With only one engineer and no dedicated product/sales owner, the launch is possible only as a highly managed services project and may take approximately 9–12 months. It is not realistic to build the complete platform and sell multiple application categories at the same time with one or two people.

## 4. Four-phase action plan

### Phase 0 — Scope freeze and design partner selection

**Duration:** 1–2 weeks

**Owner:** Founder/product lead

#### Actions

- Select one target customer type.
- Select one migration problem.
- Select one deployment model: dedicated single tenant.
- Select one source path: Excel/CSV first.
- Select one product category or season for the pilot.
- Identify 20 target accounts.
- Recruit 3 design partners.
- Obtain a small, anonymized sample from at least one prospect.
- Write pilot acceptance criteria before development begins.

#### Gate to continue

At least one customer agrees to provide real sample data and participate in weekly validation. Preferably, the customer signs a paid assessment or pilot agreement.

#### Deliverables

- One-page product offer
- Pilot proposal and statement of work
- Customer data checklist
- Security and deployment one-pager
- 15-minute demo script
- Initial target-account list

### Phase 1 — Productize the migration path

**Duration:** 3–5 weeks

**Owner:** Engineering and data/integration leads

#### Actions

- Harden the staging and import path.
- Define canonical style, BOM, material, supplier, and costing fields.
- Implement mapping review screens.
- Add confidence, warnings, errors, and approval states.
- Add import preview and difference report.
- Add duplicate and reference validation.
- Add retry and rollback handling.
- Add source-to-target lineage.
- Create demo data and repeatable migration templates.
- Package dedicated deployment instructions.

#### Gate to continue

The team can take a clean sample spreadsheet and produce a validated preview and controlled import without developer intervention for every row.

### Phase 2 — Deliver the first paid pilot

**Duration:** 4–6 weeks

**Owner:** Founder/product lead with customer team

#### Actions

- Migrate one season or product category.
- Hold weekly mapping and workflow review sessions.
- Track every manual correction.
- Validate representative records against the source system.
- Configure customer-specific forms and approvals.
- Demonstrate export or API publishing.
- Train two customer administrators.
- Run a production-readiness review.
- Capture customer-approved before/after metrics.

#### Pilot acceptance criteria

- Agreed objects imported successfully
- Customer approves the mapping decisions
- Business users can search, review, and update records
- Audit history is available
- Backup and rollback have been tested
- Approved data can be exported or published
- Customer signs off on the pilot result

### Phase 3 — Make the result repeatable

**Duration:** 4–6 weeks after the first pilot

**Owner:** Product and engineering leads

#### Actions

- Turn repeated mappings into reusable templates.
- Document source-data assumptions.
- Reduce migration services hours per customer.
- Add the second most common source format.
- Add one high-value ERP or API connector.
- Publish a case study with customer permission.
- Build partner training for consultants and integrators.
- Define support tiers and deployment runbooks.
- Decide whether the next investment is ERP, shopfloor, or another migration connector.

#### Gate to scale

At least two customers complete pilots, one proceeds toward production, and the team can estimate the work for the next customer using a repeatable scope and template library.

## 5. Marketing and sales actions

### Core message

> **Move from Excel or legacy PLM to a dedicated, AI-driven business application without losing your product data.**

### Offer to prospects

**Migration Readiness Assessment**

- Review a small sample of data.
- Identify data-quality and mapping risks.
- Show an AI-generated mapping preview.
- Explain the pilot scope and timeline.
- Provide a fixed-price proposal.

Do not offer unlimited free consulting. The assessment should be free only for highly qualified prospects or paid for a low fixed fee that is credited toward the pilot.

### Weekly commercial activity

- Contact 10 qualified accounts.
- Hold 2 discovery calls.
- Run 1 data assessment or demonstration.
- Contact 1 potential implementation partner.
- Publish 1 practical migration or data-quality article.

### Best initial channels

1. Direct outreach to fashion operations and PLM leaders
2. Fashion PLM and ERP consultants
3. Supplier and sourcing networks
4. Targeted webinars
5. Open-source GitHub repository and documentation
6. Fashion-technology conferences only after the demo and pilot offer are proven

## 6. Commercial model

Use a three-step commercial model:

1. **Assessment:** fixed scope, limited data sample, clear deliverable.
2. **Migration pilot:** fixed price based on one season or product category.
3. **Production subscription:** dedicated hosting, support, upgrades, AI services, connectors, and additional applications.

Do not price the first project as unlimited custom development. Separate:

- Standard platform capability
- Reusable migration templates
- Customer-specific configuration
- One-time data cleanup
- Custom integration
- Ongoing support and hosting

This separation protects the product roadmap and makes gross margin visible.

## 7. Resource constraints and trade-offs

### If resources are extremely limited

Use the following smaller scope:

- One founder handles sales and product decisions.
- One senior engineer handles platform and deployment.
- One data engineer or contractor handles the migration.
- Customer provides a PLM subject-matter expert.
- QA/security work is checklist-driven and reviewed by an external advisor.

Do not attempt to build a broad public SaaS launch with this team. Deliver one high-touch paid pilot and learn.

### What to stop doing

- Stop adding application categories before a paid customer requires them.
- Stop building generic features without a pilot acceptance criterion.
- Stop supporting many input formats before the first input path works reliably.
- Stop polishing AI features that do not reduce migration time or errors.
- Stop marketing the platform as “everything for everyone.”

### What to protect

- Data isolation
- Backup and restore
- Auditability
- Import correctness
- Human approval of AI decisions
- API/export capability
- Customer support responsiveness
- The reusable platform model

## 8. Go/no-go metrics

### Continue investing if

- Prospects provide real data for assessment.
- At least one prospect agrees to pay for a pilot.
- Customers confirm the migration pain is urgent.
- The pilot reduces manual work or implementation time.
- Repeated migration work becomes reusable.

### Pause or change the offer if

- Prospects like the demo but will not provide data.
- Every prospect requires a different application with no common pattern.
- Migration work is mostly manual cleanup with little reusable value.
- Customers prefer to keep Excel because the pain is not urgent.
- Security or deployment requirements cannot be met with available resources.

## 9. Final recommendation

The full AppAI vision is too large for a limited-resource market launch. The first launch is manageable if it is treated as a **productized migration service powered by the AppAI platform**.

The minimum credible plan is:

1. One customer segment
2. One migration offer
3. One input path
4. One dedicated deployment model
5. Three design partners
6. Two paid pilots
7. Approximately 3.5–3.75 FTE equivalent for the minimum team
8. Approximately 12–18 person-months for two pilots and a repeatable production package

The immediate next action is to select the first design partner and request a small anonymized data sample. The first investment should be driven by that real data, not by adding more general platform features.

