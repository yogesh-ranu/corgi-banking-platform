# Banking Platform (Neobank Work Trial) Decision Log

This is a work trial (neobank platform) with an ASP.NET Core API, an ASP.NET Core worker, a PostgreSQL-backed EF Core data layer, a React/Vite operations and customer UI, and the Neon AI assistant.

## Contents

- [Architecture](#architecture)
- [Implemented use cases](#implemented-use-cases)
- [Assumptions](#assumptions)
- [Frontend navigation](#frontend-navigation)
- [Known limitations and gaps](#known-limitations-and-gaps)
- [Decision log](#decision-log)

## Architecture

```mermaid
flowchart TD
    FE["React/Vite frontend"]
    API["Neobank.Api<br/>ASP.NET Core"]
    AI["Neon AI assistant<br/>Python/FastAPI"]
    DATA["Neobank.Data"]
    WORKER["Neobank.Worker<br/>ASP.NET Core"]
    EXT["External services and providers"]
    PROVIDER["Configured AI provider"]

    FE -->|"/api via Vite proxy (development)"| API
    FE -->|"/assistant-api (development) or VITE_ASSISTANT_API_URL"| AI
    API -->|"EF Core"| DATA
    API -->|"Stripe / Resend / signed providers"| EXT
    WORKER -->|"EF Core"| DATA
    AI -->|"OpenAI-compatible Chat Completions API"| PROVIDER

    classDef external fill:#eeeeee,stroke:#777777,color:#222222
    class EXT,PROVIDER external
```

### Backend architecture

The backend is organized as a small layered/modular monolith application rather than a strict Clean Architecture implementation:

- **API:** `Neobank.Api` is an ASP.NET Core Web API using controllers, JWT bearer authentication, authorization, Swagger, CORS, exception/problem-details handling, correlation-ID middleware, and signed-provider integration ingress.
- **Neon AI assistant:** `backend/ai-assistant` is a separate Python/FastAPI service that exposes a chat endpoint and can call an OpenAI-compatible Chat Completions provider. It provides local fallback responses when no provider API key is configured.
- **Shared data/access:** `Neobank.Data` contains EF Core entities, `NeobankDbContext`, PostgreSQL/Npgsql configuration, and shared ledger/data operations.
- **Application/domain behavior:** Ledger and financial workflows are concentrated in `LedgerService` and controller/worker orchestration code. The checkout does not have separate `Domain` and `Application` projects or a clearly separated use-case/application layer.
- **Background processing:** `Neobank.Worker` is a Generic Host process with hosted services for outbox dispatch, payment polling, hold expiry, card settlement, incoming-transfer clearing, and ledger monitoring.
- **Persistence:** PostgreSQL is accessed through EF Core and `NeobankDbContext`. Several controllers and workers inject the DbContext directly; some workflows also use `LedgerService`.
- **Repository pattern:** This application does not consistently implement a repository abstraction or `IRepository<T>`-style layer. It primarily uses EF Core DbContext plus shared services, so EF `DbSet` access and ledger operations are not fully isolated behind repository interfaces.
- **Integrations:** The API/worker register HTTP/Stripe/Resend/signature and fake-provider/card/bank dependencies through dependency injection. Provider implementations are app-specific and for trial implementations.
- **Cross-cutting concerns:** ASP.NET Core dependency injection, JWT middleware, logging scopes, correlation IDs, configuration, and exception handling are used directly across the applications.

A strict Clean Architecture organization would add explicit Application and Domain projects, inward dependency rules, use-case/port interfaces, and infrastructure adapters. A repository pattern could also be introduced for persistence boundaries. These structures are not fully present in the current checkout and should be described as planned/refactoring targets rather than implemented facts.

### Frontend architecture

The frontend is a React single-page application built with Vite:

- **Framework and routing:** React 19, React DOM, and React Router are used for application navigation and role-based route selection.
- **Entry point:** `frontend/src/main.jsx` creates the React root, configures `BrowserRouter`, defines owner, merchant, and operations routes, and handles signed-in versus sign-in application state.
- **Pages:** `frontend/src/pages/Owner.jsx` contains owner balance, payments, cards, and funding views plus the card-payment-entry component used by the merchant role; `frontend/src/pages/Ops.jsx` contains operations applications, cases, corrections, events, reconciliation, and card demos used by the merchant role.
- **API integration:** `frontend/src/api.js` centralizes the API base URL, session-storage JWT handling, bearer-header construction, fetch/error handling, and 401 logout behavior.
- **Shared UI/state hooks:** `frontend/src/ui.jsx` provides shared loading, table, field, status, and action helpers plus `useApi` for loading and optional refresh.
- **Authentication/navigation:** The JWT is decoded in the browser to obtain the role and subject, and route visibility is filtered by role. Server-side authorization remains the security boundary.
- **Styling and assets:** `frontend/src/styles.css` provides application styling; `Logo.jsx` and page components provide the UI structure.
- **State management:** State is mainly local React state/hooks and custom API hooks. No Redux/Zustand-style global state-management library is currently used.

The frontend calls `/api` through the Vite development proxy or `VITE_API_URL`/the production API configuration; it is organized by feature/page area rather than a formal domain-driven folder structure.

## Implemented use cases

### 1. Account-owner onboarding

- An applicant submits legal name, registration number, owner email, and password.
- The API creates a pending business and owner user.
- A reviewer records an approved/rejected KYB decision.
- Approval creates a ledger account and fake issued card.
- Rejection ends the current application flow as not approved.

Primary endpoints: `POST /api/onboarding/applications`, `POST /api/onboarding/applications/{businessId}/decision`.

### 2. Sign-in and OTP

- Password credentials are verified.
- Depending on development configuration, sign-in may skip OTP or require a six-digit OTP sent through Resend.
- OTP verification issues an eight-hour JWT.
- JWT claims include subject, role, and business ID for owners.

Primary endpoints: `POST /api/auth/otp/request`, `POST /api/auth/otp/verify`, `POST /api/auth/token`.

### 3. Account status and owner entitlements

- Owners check whether their business is pending, approved, or rejected.
- Account features are gated until the application is approved and the account is ready.
- An owner can inspect balance, transaction history, card timeline, and payment/card-payment lists.

Primary endpoints: `GET /api/account/status`, `GET /api/account/balance`, `GET /api/account/history`, `GET /api/account/card-timeline`.

### 4. Balance and available-funds calculation

The UI/API reports recorded, held, pending-payment, available, and incoming-pending amounts. The demonstration available-balance explanation is:

```text
available = recorded balance - active card holds - pending payments
```

Incoming pending funds are not available until they clear.

### 5. Outbound payments

- A customer submits a payee name/account and amount.
- The request requires `Idempotency-Key`.
- The demonstration creates and records a payment and exposes it for subsequent status/history views.

Primary endpoints: `POST /api/account/payments`, `GET /api/account/payments`.

### 6. Card authorization and card activity

- A signed processor call authorizes a card transaction.
- Card holds are represented in account/card authorization state.
- Settlements and reversals can update the authorization timeline and ledger.
- Owners can view card authorizations and card timeline entries.

Primary endpoints:

- `POST /api/integration/card-authorisations`
- `POST /api/integration/events/processor`
- `GET /api/account/card-timeline`
- `GET /api/account/card-payments`
- `POST /api/account/card-payments`

### 7. Stripe account funding

Stripe is used for account funding only, not card purchases or outbound payments.

- An owner creates a USD Checkout Session.
- A pending incoming transfer is created.
- A signed Stripe webhook for `checkout.session.completed` or `checkout.session.async_payment_succeeded` clears the transfer and posts available funds.

Primary endpoints: `POST /api/account/funding/checkout`, `POST /api/stripe/webhook`.

### 8. Processor and bank event ingestion

- Signed integration events are accepted for processor and bank event types.
- Event type/provider combinations are restricted.
- Event payloads are processed through the ledger.
- Processing failures can open an operations case with event context.

The demonstration supports processor card event ingress and bank/transfer/payment event ingress on `POST /api/integration/events/{provider}`.

### 9. Operations cases

- Operations users list open or otherwise filtered cases.
- Reviewer tooling can create demonstration cases and card events.
- Event detail views correlate inbound events to journal entries and lines.
- Cases provide the starting point for investigation and correction.

Primary endpoints include `GET /api/ops/cases`, `POST /api/ops/dummy-cases`, `GET /api/ops/events/{provider}/{eventId}`, and `GET /api/lookup/ops/events`.

### 10. Corrections and maker-checker approval

- A reviewer proposes a correction against an open case.
- An approver approves or rejects the correction.
- Approval is ledger/audit behavior; rejection changes the correction status.

Primary endpoints: `POST /api/ops/corrections`, `POST /api/ops/corrections/{id}/approve`, `POST /api/ops/corrections/{id}/reject`.

### 11. Reconciliation

- A reviewer imports external records from a named source file.
- The demonstration stores external records and invokes reconciliation to return differences.
- A source-file name may not be imported more than once.

Primary endpoint: `POST /api/ops/reconciliations`.

### 12. Background worker processing

The worker hosts services for:

- outbox dispatch;
- payment status polling;
- hold expiry;
- card settlement;
- incoming transfer clearing;
- ledger monitoring.

## Assumptions

The following assumptions are used by this documentation and should be validated against product and compliance requirements:

- PostgreSQL is the supported relational database and an existing schema compatible with the EF Core model is available.
- Monetary API fields are represented as integer cents and, in the implemented funding and card flows, use USD.
- The API and worker connect to the same logical Neobank database/schema.
- Local development uses the API on `http://localhost:5082`, the Vite UI on `http://localhost:5173`, and the Vite `/api` proxy by default.
- The repository is intended for controlled demonstration/development, not production deployment.
- KYB review, card issuance/authorization, processor events, bank/payment behavior, OTP delivery, and funding dependencies may be mocked or controlled by fake/development implementations.
- Owner, Merchant, operations reviewer, operations approver, and other operations roles are sufficient for the demonstration authorization model; production role granularity is not defined.
- An approved application creates or repairs the account/card setup and is sufficient for the demonstration account-ready gate.
- Incoming, held, pending-payment, and recorded funds follow the demonstration balance model and should not be interpreted as legal or regulatory ledger guidance.
- Provider and Stripe events can be signed/verified using configured development secrets, and event processing is sufficient for the demonstration.
- Idempotency and deduplication are demonstrated where implemented, but durable end-to-end guarantees are not assumed.
- Integration event processing is synchronous and in-process for this demonstration rather than guaranteed by a durable message broker.
- The fake bank is run within the demonstration worker process and its in-memory state is not persistent across restarts.
- Database migrations/schema/seed scripts are supplied by an external environment or must be added to the repository before repeatable setup can be assumed.
- Environment-specific credentials are not production secrets and must be replaced or removed before deployment.
- The Neon AI assistant uses an OpenAI-compatible provider when `OPENAI_API_KEY` is configured; `openrouter/free` is the default model and the service falls back to local navigation guidance without a key.
- Neon is a demonstration guidance/chat assistant and is not assumed to execute banking actions or have direct account/ledger access.
- No clean build, test suite, security review, penetration test, or production resilience test is assumed unless independently run and documented.

## Frontend navigation

- **Neon AI assistant**: a shared React assistant widget provides conversational guidance for balances, payments, cards, funding, and application navigation.

### Owner

- **Balance**: account status and balance
- **Payments**: create/list payments
- **Card Activity**: card timeline
- **Fund Account**: Stripe Checkout funding

Owner features are shown only after the application is approved and an account is ready.

### Merchant

- **Card Payment Entry**: create card-payment demonstrations
- **Card Authorization**: review and act on card authorizations

The Merchant role is assigned the `MERCHANT` JWT role and is authorized for the
merchant-only frontend routes and corresponding API operations. Merchant
credentials are environment-specific and should be provisioned securely.

### Operations

- **Applications**: onboarding review
- **Cases**: case operations
- **Corrections**: maker-checker corrections
- **Events**: inbound event detail
- **Reconcile**: external-record import

Reviewer and approver capabilities are split according to route/UI role configuration.

## Known demonstration limitations and gaps

- KYB, card issuer, and bank integrations are fake implementations.
- The fake bank is in-memory and can lose payment state on worker restart; payments submitted before restart can remain pending.
- Integration events are processed in request/webhook handling; this is not a durable message queue architecture.
- Correlation IDs are returned/generated at the API boundary and are not established as an API-to-worker propagation contract.
- Development OTP and signing helpers are not production identity or key-management services.
- Neon provider responses are dependent on external AI availability and are not audited as financial advice or transaction instructions; the demonstration does not establish prompt/data-retention, prompt-injection, grounding, or provider-security controls.
- Neon may provide fallback navigation guidance when no AI provider key is configured, but it does not execute account operations or call the Neobank API directly.
- Onboarding applications are open to anonymous callers and have no demonstration rate limiting.
- The fake/demonstration behavior and database schema should not be assumed to satisfy production financial, KYC/KYB, PCI, AML, fraud, audit, retention, or resilience requirements.
- No database migration/schema/seed scripts are included in this checkout.
- Reconciliation imports external records and calculates differences, but the demonstration does not implement every status-difference check described in any external design document.
- Where an external design document differs from implementation/schema behavior, implementation/schema behavior is not automatically authoritative; those differences need an explicit product and compliance decision.
- The README previously stated a full build/test run; no such result is claimed here.

## Decision log

| ID | Decision | Status | Rationale / consequence |
| --- | --- | --- | --- |
| ADR-001 | Use ASP.NET Core API, worker, EF Core, and React/Vite. | Implemented | Separates user/integration ingress, background processing, shared data access, and UI for the demonstration. |
| ADR-002 | Share `Neobank.Data` and PostgreSQL between API and worker. | Implemented | Provides a single EF Core model and ledger/data access layer; deployments must manage schema ownership and migration coordination. |
| ADR-003 | Keep onboarding as pending → approved/rejected. | Implemented | Models an application gate and prevents owner features until approval/account readiness. |
| ADR-004 | Use password verification plus optional Resend OTP for development sign-in. | Implemented | Adds a second factor to the development flow; OTP and delivery configuration are not production identity infrastructure. |
| ADR-005 | Issue short-lived JWTs with issuer/audience/role/business claims. | Implemented | Enables route authorization and owner business scoping; key rotation, refresh, revocation, and MFA lifecycle remain production concerns. |
| ADR-006 | Use Stripe only for account funding, not purchases or outbound payments. | Implemented | Keeps card purchases and outbound payment flows on processor/bank integrations instead of conflating Stripe with account operations. |
| ADR-007 | Record Stripe funding pending and post ledger funds only after signed successful webhook events. | Implemented | Avoids treating Checkout initiation as payment; webhook signature and event handling are required. |
| ADR-008 | Use signed processor/bank integration ingress. | Implemented | Adds provider authentication and request verification; development signing helper and secrets are not production key management. |
| ADR-009 | Process integration events synchronously in request/webhook handling. | Implemented | Simpler for the demonstration, but not a durable or independently retryable queue architecture. |
| ADR-010 | Use card holds and account balance components for available-funds calculation. | Implemented | Available funds exclude active holds and pending payments; incoming pending funds remain unavailable until clear. |
| ADR-011 | Require an idempotency key for outbound payment creation. | Implemented | Provides a client key for repeat-safe payment requests; end-to-end retry semantics should be verified and hardened for production. |
| ADR-012 | Support reviewer/approver maker-checker correction flow. | Implemented | Separates proposal and approval/rejection; role and audit controls need production review. |
| ADR-013 | Store external reconciliation records per source-file import. | Implemented | Prevents the same source file from being imported twice; reconciliation difference semantics remain incomplete/proprietary. |
| ADR-014 | Use fake KYB, card issuer, and bank implementations. | Implemented | Makes the demonstration runnable without regulated or external providers, but behavior is not production-equivalent. |
| ADR-015 | Add an API response `X-Correlation-ID` and development logging scope. | Partial | Useful request tracing; propagation to worker/provider calls and durable tracing is not established. |
| ADR-016 | Use CORS permissive policy in the demonstration API. | Implemented | Simplifies local cross-origin development; production must allow-list origins and methods/headers. |
| ADR-017 | Keep database provisioning artifacts out-of-repository in this checkout. | Observed gap | No migration/schema/seed scripts are present, so repeatable environment setup is blocked; resolution is required. |
| ADR-018 | Treat environment-specific credentials as sensitive and outside source control. | Required follow-up | Existing environment configuration should be audited, credentials rotated if real/exposed, and secrets moved to secure configuration. |
| ADR-019 | Run Neon as a separate Python/FastAPI AI assistant using an OpenAI-compatible Chat Completions provider. | Implemented | Keeps assistant concerns and provider integration outside the .NET API/worker and allows local fallback guidance without a provider key; production requires approval of provider, data handling, prompt/security controls, grounding, and operational safeguards. |
| ADR-020 | Add a dedicated Merchant role for card payment entry and card authorization. | Implemented | Separates merchant card operations from owner and operations UI/API permissions; secure environment-specific credential provisioning and production lifecycle controls remain required. |

### Items requiring explicit decision

1. Which system owns database schema/migrations, and will migrations be EF migrations or SQL scripts?
2. What are the authoritative reconciliation status/difference rules?
3. Which card settlement/reversal edge cases are in scope, and how should partial reversals be represented?
4. What retry, inbox/outbox, deduplication, and queue semantics are required for integrations?
5. Which KYB, card issuer, bank, identity, payment, and key-management providers will be used in production?
6. What refresh-token, revocation, MFA, OTP throttling, account lockout, and password policy behavior is required?
7. What are the approved demonstration-to-production compliance, audit, retention, PCI, AML/fraud, and resilience controls?
8. Which AI provider/model, data-retention policy, prompt and output controls, grounding approach, monitoring, fallback behavior, and cost/rate limits are approved for Neon?
