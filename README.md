# Work Trial 3 - Neobank Banking Platform

## Contents

- [Background](#background)
- [Role Entitlements](#role-entitlements--personas)
- [Live App & Demo Details](#live-app--demo-details)
- [Test Scenario (Out of Box)](#test-scenario)
- [Projects](#projects)
- [Running locally](#running-locally)
- [Run (.NET 10 SDK, PostgreSQL 14+)](#run-net-10-sdk-postgresql-14Run)
- [Card flow](#card-flow)
- [Stripe account funding](#stripe-account-funding)
- [Resend OTP login](#resend-otp-login)
- [Known limitations and gaps](#known-limitations-and-gaps)

## Background

Neobank is a banking application for demonstrating core neobank capabilities in a controlled development environment. It models the interaction between customer-facing account operations, operational review tools, external payment/funding providers, and background financial processing.



## Role Entitlements / Personas
The application provides owner, merchant, and operations personas:
- Account owners can apply for onboarding, sign in, view account status and balances, create payments, view card activity and fund an account through Stripe.
- Merchant users can enter card payments and review or act on card authorizations.
- Operations users can review onboarding applications, investigate and manage cases, perform maker-checker corrections, review card and integration events, and reconcile external records.

## Live app & Demo Details

- Live app url : https://corgi-banking-platform-1.onrender.com (Render free tier: if it has been idle, the first request can take ~30 seconds to respond)

- Demo video : https://docs.google.com/videos/d/1qcKqmWsyy2SaSPUjNLsqL_k1ubGmHALynxT76p9FHls/play?usp=sharing

- Decision log: docs/adr/Decisions.md 
 
- Architecture: docs/architecture/corgi-banking-platform.svg

- Presentation Deck: docs/architecture/NeoBank-deck 

- Evidences from Sandbox: docs/evidences/Evidence1-StripeTransactions.png + docs/evidences/Evidence1-ResendEmail docs

- Tech Stack: React + JavaScript + Vite + CSS · ASP.NET Core API + Worker + EF Core · PostgreSQL · JWT · Stripe + Resend · Python + FastAPI + Uvicorn · OpenAI-compatible Chat Completions (GPT-4o-mini default) + HTTPX

#### Application credentials
| Role                | Email                      | Password     | 
|---------------------|----------------------------|--------------|
| Business User/Owner | businessuser@neobank.local | Password123! |
| Merchant            | merchant@neobank.local     | Password123! |
| Reviewer            | reviewer@neobank.local     | Password123! |
| Approver            | approver@neobank.local     | Password123! |
| Business User with OTP verification | Real Email Id required | Password required |



**Note**: The Background Worker Service is a paid feature on Render, so it is currently running locally. Payment processing may not complete successfully unless the Background Worker is running, as it is responsible for progressing payment statuses through the different stages of the payment lifecycle.


## Test Scenario (Out of Box)

### Test scenario

Generate a card payment and verify the reject/return and reversal flows.

1. Send a Payment using Payments screen that will be Rejected or Returned from Receiver Bank
- Go to Payments Screen 
- Add Payee Name as 
    - "REJECT" for Rejected payment
    - "RETURN" for Returned Payment
- Fill all other details
- Send payment

2. Generate a card payment using the Card Entry Screen
- Sign in with a provisioned `MERCHANT` account.
- Go to Card Payment Entry Screen
- Enter payment details
- After some time card issuer bank will settle the payment 
- Card entry will be shown on User's history

3. Reverse the payment from the Card Authorization Screen.
- Sign in with a provisioned `MERCHANT` account.
- Go to Card Authorization Screen
- Select action and Account
- Load the Authorizations
- Fill all other details
- Send Settlement event


## Projects

| Path | Responsibility |
| --- | --- |
| `backend/src/Neobank.Api` | HTTP API, authentication/authorization, controllers, Swagger, signed-provider ingress |
| `backend/src/Neobank.Data` | EF Core entities/context, ledger operations, database functions/queries, shared domain data access |
| `backend/src/Neobank.Worker` | Outbox dispatch and scheduled/status jobs: payments, holds, cards, incoming transfers, and monitoring |
| `backend/ai-assistant` | Python FastAPI service for the Neon AI assistant |
| `frontend` | Customer-owner, merchant, and operations React UI |
| `backend/tests` | Test-project location if present in the checkout |

The API and worker share `Neobank.Data`. The API is the synchronous product and integration boundary; the worker performs background and scheduled processing.

The editable draw.io architecture diagram is available at [`architecture/corgi-banking-platform.drawio`](architecture/corgi-banking-platform.drawio).

## Running locally

### Prerequisites

- .NET 10 SDK
- Node.js and npm compatible with the Vite frontend
- PostgreSQL 14+ (or a compatible PostgreSQL instance)
- A pre-existing database/schema matching the EF Core model

The repository does **not** currently include `db/schema.sql`, `db/seed.sql`, EF migrations, or a seed project. Provisioning instructions such as `createdb` followed by those missing files cannot currently be completed from this checkout. Point the API and worker at an already-provisioned database/schema, or add migrations/schema scripts before relying on local setup.

### Start the API

From the repository root:

```powershell
cd backend
dotnet restore Neobank.slnx
dotnet build Neobank.slnx
dotnet run --project src/Neobank.Api/Neobank.Api.csproj
```

The API launch profile uses `http://localhost:5082` and Swagger at `/swagger`.

### Start the worker

In another terminal:

```powershell
cd backend
dotnet run --project src/Neobank.Worker/Neobank.Worker.csproj
```

Configure the worker connection string explicitly; do not rely on the checked-in development placeholder.

### Start the frontend

```powershell
cd frontend
npm install
npm run dev
```

The Vite development server uses `http://localhost:5173` and proxies `/api` to `http://localhost:5082` unless `VITE_API_URL` is set.

### Start the Neon AI assistant

```powershell
cd backend/ai-assistant
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
uvicorn app.main:app --reload --port 8000
```

The frontend proxies `/assistant-api` to `http://localhost:8000` by default. Neon works with built-in navigation guidance when no provider credentials are configured. To use an OpenAI-compatible chat-completions provider, set:

- `OPENAI_API_KEY`
- `OPENAI_BASE_URL` (optional, defaults to `https://api.openai.com/v1`)
- `OPENAI_MODEL` (optional, defaults to `gpt-4o-mini`)
- `ALLOWED_ORIGINS` (comma-separated; defaults to `http://localhost:5173`)

For a deployed frontend, set `VITE_ASSISTANT_API_URL` to the public FastAPI base URL when building the frontend. Set the FastAPI `ALLOWED_ORIGINS` environment variable to include the deployed frontend origin (for example, `https://your-app.example.com`) so browser CORS requests are accepted. The frontend does not default to `/assistant-api` in production because static hosting has no built-in proxy for that path.

To build the assistant container from the backend directory:

```powershell
cd backend
docker build -f Dockerfile.ai-assistant -t neobank-ai-assistant .
```

### Build/verification commands

```powershell
dotnet build backend/Neobank.slnx
npm --prefix frontend run build
```

A clean build and test run should be performed in the target environment because the app status in this README is not a substitute for verification.


## Run (.NET 10 SDK, PostgreSQL 14+)
    createdb -U postgres neobank
    psql -U postgres -d neobank -v ON_ERROR_STOP=1 -f db/schema.sql
    psql -U postgres -d neobank -v ON_ERROR_STOP=1 -f db/seed.sql
    dotnet build Neobank.slnx
    dotnet run --project src/Neobank.Api
    dotnet run --project src/Neobank.Worker

Set the database password in both `appsettings.json` files.

## Card flow
1. `POST /api/integration/card-authorisations`
   `{"cardToken":"<card.processor_token>","authRef":"A1","amountCents":8000,"merchant":"Shop"}`
2. `POST /api/integration/events/processor` with type `card.settled`, data `auth_ref`, `settlement_ref`, `amount_cents`
3. Same endpoint, type `card.settlement_reversed`, data `auth_ref`, `reversal_ref`, `amount_cents`

Both need an `X-Signature` header (sign with `POST /api/dev/sign/processor`).

## Stripe account funding

Stripe is used only for account funding; it is not used for card purchases or outbound payments.
Configure these environment variables (or matching `Stripe` appsettings values):

- `Stripe__SecretKey`
- `Stripe__WebhookSecret`
- `Stripe__SuccessUrl`
- `Stripe__CancelUrl`

Create a Stripe webhook endpoint for `/api/stripe/webhook` subscribed to
`checkout.session.completed` and `checkout.session.async_payment_succeeded`.
Checkout is USD-denominated and creates a pending incoming transfer; the signed webhook
clears it and posts the available funds to the account ledger only after Stripe confirms payment.

## Resend OTP login

The development login flow verifies the password, sends a six-digit OTP via Resend,
and issues the JWT only after the OTP is verified.

Configure via environment variables:

- `Resend__ApiKey`
- `Resend__From`

The requested sender is `Neobank <onboarding@resend.dev>`. The Resend test sender can
normally only deliver to the email address associated with the Resend account. Use a
verified domain sender for production or for other recipient addresses.

## Known limitations and gaps

- KYB, card issuer, and bank integrations are fake implementations.
- The fake bank is in-memory and can lose payment state on worker restart; payments submitted before restart can remain pending.
- Integration events are processed in request/webhook handling; this is not a durable message queue architecture.
- Correlation IDs are returned/generated at the API boundary and are not established as an API-to-worker propagation contract.
- Development OTP and signing helpers are not production identity or key-management services.
- Onboarding applications are open to anonymous callers and have no rate limiting.
- The fake behavior and database schema should not be assumed to satisfy production financial, KYC/KYB, PCI, AML, fraud, audit, retention, or resilience requirements.
- No database migration/schema/seed scripts are included in this checkout.
- Reconciliation imports external records and calculates differences, but the demonstration does not implement every status-difference check described in any external design document.
- Where an external design document differs from implementation/schema behavior, implementation/schema behavior is not automatically authoritative; those differences need an explicit product and compliance decision.
- The README previously stated a full build/test run; no such result is claimed here.
