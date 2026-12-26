# Neobank POC

Code has not been built, run or tested.

## Projects
- `src/Neobank.Api`: Web API
- `src/Neobank.Worker`: outbox dispatch, payment status, hold expiry, monitoring
- `src/Neobank.Data`: EF Core model and database function calls, shared by both

## Run (.NET 10 SDK, PostgreSQL 14+)
    createdb -U postgres neobank
    psql -U postgres -d neobank -v ON_ERROR_STOP=1 -f db/schema.sql
    psql -U postgres -d neobank -v ON_ERROR_STOP=1 -f db/seed.sql
    dotnet build Neobank.slnx
    dotnet run --project src/Neobank.Api
    dotnet run --project src/Neobank.Worker

Set the database password in both `appsettings.json` files. Then use `requests.http`.

## Card flow
1. `POST /api/integration/card-authorisations`
   `{"cardToken":"<card.processor_token>","authRef":"A1","amountCents":8000,"merchant":"Shop"}`
2. `POST /api/integration/events/processor` with type `card.settled`, data `auth_ref`, `settlement_ref`, `amount_cents`
3. Same endpoint, type `card.settlement_reversed`, data `auth_ref`, `reversal_ref`, `amount_cents`

Both need an `X-Signature` header (sign with `POST /api/auth/sign/processor`).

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

## Where the document and schema differ (the code follows the schema)
- Currency: document and schema use USD.
- Settlement with no hold: document says post and flag, schema only opens a case.
- Reconciliation: document asks for status differences, `reconcile` does not check them.

## POC limits
- KYB, card issuer and bank are fakes. The fake bank forgets payments when the Worker restarts,
  so ones already submitted then stay Pending.
- Events are processed within the webhook request; there is no message queue.
- Development login uses password verification plus a Resend-delivered OTP.
- Onboarding applications are open to anyone and have no rate limit.
- Correlation IDs are not passed from the API to the Worker.
