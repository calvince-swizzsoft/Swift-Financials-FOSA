# Matatu SACCO Transport ↔ SwiftFinancials: integration requirements

**From:** the Matatu SACCO Transport team
**To:** the SwiftFinancials team
**Status:** request for review. Nothing is connected yet: Transport runs against a stand-in that returns demo data.

## 1. Summary

Matatu SACCO Transport handles the SACCO's transport operations: trips and tickets, parcels, vehicle onboarding, cash desks
and payouts to vehicle owners. SwiftFinancials stays the **system of record** for members, their accounts and the general
ledger. Transport never keeps its own ledger. It posts every shilling it handles to SwiftFinancials as a journal.

To go live, Transport needs SwiftFinancials to provide these:

| # | What | Why |
|---|---|---|
| 1 | Member search and lookup | Link vehicle owners and member crew to their SwiftFinancials record |
| 2 | A member's accounts | Pick the savings account that receives an owner's payout or pays an onboarding fee |
| 3 | **Post a journal (idempotent)** | Every fare, parcel charge, fee, refund and payout |
| 4 | Look up a posting by our reference | Safe retries and nightly reconciliation |
| 5 | GL account balance | Nightly check that the holding account matches Transport's records |
| 6 | Member changes since a time | Keep Transport's copy of names, phones and status current |
| 7 | API authentication (HMAC) | Machine-to-machine access, no user sessions |

Sections 4–6 give the detail. Section 8 lists the questions we need answered.

## 2. How the two systems split the work

| Owned by SwiftFinancials | Owned by Transport |
|---|---|
| Members: name, phone, ID number, membership number, active/locked status | Vehicles, crew, routes, trips, tickets, parcels, stations |
| Member accounts (savings) and balances | Who owns which vehicle, and the commission % per SACCO |
| General ledger, journals, GL mapping | Revenue lines per ticket/parcel, settlements, cash-desk shifts |
| Teller cash receipts | Counter cash taken by Transport staff (posted to a clearing GL) |

Transport keeps a **read-only copy** of member details for display and search speed. SwiftFinancials always wins if the
two differ.

## 3. Multi-SACCO

Each SACCO has its own SwiftFinancials deployment and database. For each SACCO, Transport stores the base URL,
API key id, secret and default branch id, and chooses which ones to use from the SACCO the request is for. We never send
a tenant header for you to trust. Each key belongs to one SACCO's deployment.

**Request:** please confirm the tenant is no longer hard-coded in `RuntimeContextFactory`, or tell us the plan to fix
that. Without the fix, a second SACCO can't be connected safely.

## 4. API we need

Base path: `/api/transport/v1`. JSON, UTF-8, HTTPS only. Amounts are KES as decimals with 2 places. Times are ISO 8601
with an offset. Ids are the SwiftFinancials GUIDs.

### 4.1 Search members

`GET /members?q={text}&by={memberNo|idNo|name|phone}`

Used when linking a vehicle owner or a member crew member, and (new) when a vehicle owner signs in to the owner portal
with their phone number. **`by=phone` is new** compared with our earlier plan. Phone numbers are sent as `2547XXXXXXXX`.

```json
[
  {
    "customerId": "6f1c…",
    "membershipNo": "M-01234",
    "fullName": "Jane Wanjiru",
    "phone": "254712345678",
    "nationalId": "12345678",
    "isActive": true,
    "isLocked": false
  }
]
```

### 4.2 Get one member

`GET /members/{customerId}` returns the same shape as one item above. A member who doesn't exist gives **404**. That
must stay distinct from "SwiftFinancials unavailable" (5xx), because we treat the two differently.

### 4.3 A member's accounts

`GET /members/{customerId}/accounts`

```json
[
  {
    "accountId": "a2b3…",
    "accountNumber": "0012345678",
    "productName": "Ordinary Savings",
    "kind": "Savings",
    "isActive": true,
    "isLocked": false,
    "availableBalance": 15230.50
  }
]
```

`kind` is one of `Savings`, `Loan`, `Investment`, `Other`. Transport only debits or credits active, unlocked savings
accounts.

### 4.4 Post a journal

`POST /postings`

Every posting has **exactly two sides**. A side is either a GL code (section 5) or a member account.

```json
{
  "externalReference": "ESS-PAY-261129-0042",
  "amount": 1500.00,
  "debit":  { "gl": "TransportMobileMoneyClearing" },
  "credit": { "gl": "TransportRevenueHolding" },
  "transactionCode": "PassengerFare",
  "description": "Fare ESS-261129-0007 (ESS-PAY-261129-0042)"
}
```

A member-account side looks like `{ "customerId": "6f1c…", "accountId": "a2b3…" }`.

Response `200`:

```json
{ "externalReference": "ESS-PAY-261129-0042", "journalId": "J-998877", "postedAt": "2026-11-29T10:15:00+03:00" }
```

**Idempotency is required:**
- Posting the same `externalReference` again must **return the original result with 200**, never a second journal and
  never an error.
- Transport retries until it gets an answer, so this is the rule that makes retries safe.

**Errors:**

| Case | Status | Body `code` |
|---|---|---|
| Not enough money in a member account | 422 | `insufficient_funds` |
| Account closed or locked, unknown GL code, bad amount | 422 | a specific code with a message |
| SwiftFinancials unavailable | 503 or timeout | — |

Transport treats 5xx and timeouts as "try again later" (backing off from 1 minute up to hours). It treats 4xx as final
and alerts Finance.

Debiting a member's savings (onboarding fees) is the one call a staff member waits on, because they must see
"insufficient funds" at once. Everything else goes out in the background.

### 4.5 Look up a posting

`GET /postings/{externalReference}` returns the same body as a successful post, or 404 if we never posted it. We use it
to settle doubt after a timeout and for nightly reconciliation.

### 4.6 GL balance

`GET /gl-accounts/{code}/balance` returns `{ "code": "TransportRevenueHolding", "balance": 245300.00, "asOf": "…" }`,
with balance = debits − credits.

Every night Transport checks this rule:

> `TransportRevenueHolding` balance in SwiftFinancials = money Transport holds for owners that has not been paid out yet.

A difference is shown to Finance as an exception the next morning.

### 4.7 Member changes (new)

`GET /members/changes?since={ISO time}` returns members whose name, phone, ID number, active or locked status changed
after that time, in the shape of 4.1. Transport calls it every few minutes.

A webhook to us would also work. A changes endpoint is simpler for both sides, so we suggest that first.

Why this matters:
- **Phone:** the owner portal sends sign-in codes to the member's phone, so a changed number must reach us quickly.
- **Locked or inactive:** we stop paying out to a member who is locked or inactive.

### 4.8 SMS (optional)

Transport now sends SMS through its own gateway account per SACCO. `POST /notifications/sms` from our earlier plan is
**only needed if the SACCO wants SMS to go out under SwiftFinancials' sender ID**. Please tell us which you prefer. If
you keep it, a `branchId` is needed for TextAlert.

## 5. GL codes and transaction codes

Please add these as **new enum values only**, with no schema changes. Finance maps each GL code to a real GL account per
SACCO in the existing System GL Account Mapping screen.

**GL account codes** (`SystemGeneralLedgerAccountCode`):

| Code | Nature | Used for |
|---|---|---|
| `TransportMobileMoneyClearing` | Asset (clearing) | M-Pesa received, waiting for bank settlement |
| `TransportCashClearing` | Asset (clearing) | **New:** cash taken at Transport counters, waiting to be banked |
| `TransportRevenueHolding` | Liability | Fares and parcel charges received, not yet split and paid out |
| `FareCommissionIncome` | Income | SACCO commission on fares |
| `ParcelCommissionIncome` | Income | SACCO commission on parcels |
| `ParcelInsuranceIncome` | Income | **New:** parcel insurance premiums, 100% the SACCO's, never shared with owners |
| `VehicleOnboardingIncome` | Income | Vehicle onboarding fees |

**Transaction codes** (`SystemTransactionCode`): `VehicleOnboardingFee`, `ParcelCharge`, `PassengerFare`,
`TransportCommission`, `OwnerSettlement`, `TransportRefund`.

**Channel:** `AlternateChannelType.Transport = 512`, the next free flag after `Broker = 256`. Please confirm it's still
free.

## 6. The journals Transport posts

### 6.1 When money comes in (one journal per payment)

| Event | Debit | Credit | Code | Reference |
|---|---|---|---|---|
| Fare or parcel paid by M-Pesa | `TransportMobileMoneyClearing` | `TransportRevenueHolding` | `PassengerFare` / `ParcelCharge` | payment reference |
| Fare or parcel paid in cash at a Transport counter | `TransportCashClearing` | `TransportRevenueHolding` | same | payment reference |
| Cash handed in by crew for passengers picked up on the road | `TransportCashClearing` | `TransportRevenueHolding` | `PassengerFare` | payment reference |
| Onboarding fee from member savings | Member savings account | `VehicleOnboardingIncome` | `VehicleOnboardingFee` | payment reference |
| Onboarding fee by M-Pesa or cash | the clearing GL | `VehicleOnboardingIncome` | `VehicleOnboardingFee` | payment reference |

### 6.2 Refunds

A refund reverses the original journal: debit and credit swap, code `TransportRefund`, reference
`{original reference}-RF`.

### 6.3 Paying vehicle owners (settlement; default daily, per owner)

Revenue sits in `TransportRevenueHolding` until the trip is completed. Each settlement then posts up to four journals:

| Reference | Debit | Credit | Code |
|---|---|---|---|
| `{settlementRef}-COMF` | `TransportRevenueHolding` | `FareCommissionIncome` | `TransportCommission` |
| `{settlementRef}-COMP` | `TransportRevenueHolding` | `ParcelCommissionIncome` | `TransportCommission` |
| `{settlementRef}-INS` | `TransportRevenueHolding` | `ParcelInsuranceIncome` | `TransportCommission` |
| `{settlementRef}-OWN` | `TransportRevenueHolding` | Owner's savings account | `OwnerSettlement` |

How settlements behave:
- If refunds after an earlier payout make a commission negative, that journal is posted the other way round.
- If the owner's account is closed or locked, nothing is posted to them. The money stays in holding and Finance is alerted.

### 6.4 Volume

- About one journal per paid ticket or parcel.
- Two to four journals per owner per day.

For one SACCO, we expect a few hundred to a few thousand journals a day.

## 7. Security

- **HMAC-SHA256** over `timestamp + method + path + body`, sent in headers. The clock window is 5 minutes, and the
  comparison must be constant-time.
- One key id and secret **per SACCO deployment**.
- HTTPS only. You may also allowlist our server IPs, which we'll send separately.
- Secrets are exchanged over a secure channel, never by email.

Transport stores secrets in its secret store, keyed by SACCO. Phone numbers and journal payloads are wiped from our
outbox once they're delivered.

## 8. Questions for SwiftFinancials

1. Can a split (commission and owner share) be posted as **one** journal with `AddJournalWithApportionmentsAsync`? If
   yes, we'll send one posting per settlement instead of two to four.
2. Can you provide `by=phone` member search (4.1) and the member changes feed (4.7)?
3. Teller cash: when an owner pays an onboarding fee at a SwiftFinancials teller, how can Transport look up and verify
   the receipt number?
4. **Cash-up differences:** when a Transport cashier's cash is short or over, which GL should take the difference? It's
   not posted today; we only record it, and the Supervisor or Manager approves it.
5. Banking of cash: who moves money from `TransportCashClearing` and `TransportMobileMoneyClearing` to the bank, and
   should Transport post that or will SwiftFinancials?
6. Finance confirmations:
   - Income is recognised when cash is received (cash basis) for onboarding fees.
   - When an owner's net is negative after refunds, it is carried to their next settlement rather than debited from
     their savings.
7. Should SMS keep going through our gateway, or through SwiftFinancials (4.8)?
8. A **test environment** we can connect to, with test members and accounts, and the timeline for production.

## 9. Proposed steps

1. SwiftFinancials reviews this document and answers section 8.
2. SwiftFinancials adds the enum values (section 5) and the endpoints (section 4) in a test environment.
3. Transport switches from the stand-in to the real client against the test environment. We run our end-to-end
   scenarios: ticket, parcel, refund, onboarding fee from savings, daily settlement and nightly reconciliation.
4. Finance maps the GL codes for the first SACCO and checks a day's journals.
5. Go live for one SACCO, then add others with configuration only.
