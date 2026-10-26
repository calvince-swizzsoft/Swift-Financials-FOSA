# HR Portal API

Base URL: `http://<server>:8081/backend`

## Authentication

| Method | Endpoint | Body |
| --- | --- | --- |
| POST | `/api/auth/login` | `{ "userName": "...", "password": "..." }` |
| POST | `/api/auth/confirm-email` | `{ "userId": "...", "code": "..." }` |
| POST | `/api/auth/change-initial-password` | `{ "userName": "...", "currentPassword": "...", "newPassword": "...", "confirmPassword": "..." }` |

Login returns `{ "token": "...", "UserName": "...", "roles": [] }`.
If it returns `requiresPasswordChange: true`, change the initial password to obtain a token.
There is no self-registration endpoint. Accounts must be linked to an existing, unlocked employee.

Send JSON bodies and include this header on all HR portal requests:

```http
Authorization: Bearer <token>
```

## Employee profile

Routes below start with `/api/hr-portal`.

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/me` | Get own employee profile |
| PUT | `/me` | Update contact email/mobile only |

Profile update body (send either or both fields; null clears a field):

```json
{
  "CustomerAddressEmail": "employee@example.com",
  "CustomerAddressMobileLine": "+254700000000"
}
```

## Personal payslips

All routes are authenticated GET requests under `/api/hr-portal/me/payslips`.
Employee identity is derived from the token and checked against an existing,
unlocked employee. No employee ID is accepted from the client.

| Route | Purpose |
| --- | --- |
| `?pageIndex=0&pageSize=20` | Own posted payslip history, newest first |
| `/{id}` | Own posted payslip details |
| `/{id}/entries` | Own posted payslip earnings/deductions |

History uses the standard portal page envelope. Page index starts at zero;
page size must be 1–100. Empty history returns an empty PageCollection.
Header fields: Id, SalaryPeriodId, SalaryPeriodPostingPeriodDescription,
SalaryPeriodMonth, SalaryPeriodMonthDescription, Status, StatusDescription,
NetPay, CreatedDate. Period labels are included for display/filtering without
exposing the payroll-wide salary-period catalogue.
Entry fields: Id, PaySlipId, Description, SalaryHeadType,
SalaryHeadTypeDescription, SalaryHeadCategory, SalaryHeadCategoryDescription,
Principal, Interest. Internal G/L and customer-account configuration is omitted.
Missing, foreign-owned and unposted payslips return the same 404 response.
Unlinked/locked employees receive 403. No payroll processing, posting, closing,
salary-card maintenance, payroll-wide summaries or PDF download is exposed.

## Personal leave

| Method | Route | Query/body |
| --- | --- | --- |
| GET | `/me/leave-types` | Eligible leave types |
| GET | `/me/leave-applications` | `pageIndex=0&pageSize=20` |
| GET | `/me/leave-applications/{id}` | Own application |
| GET | `/me/leave-balances` | Required: `leaveTypeId`, `asAt`; optional: `pageIndex=0` |
| GET | `/me/leave-preview` | Required: `leaveTypeId`, `start`, `end`; optional: `excludedId` for an own application being edited |
| POST | `/me/leave-applications` | Leave body below |
| PUT | `/me/leave-applications/{id}` | Leave body below; pending only |
| POST | `/me/leave-applications/{id}/withdraw` | No body; pending only |
| POST | `/me/leave-applications/{id}/retry-notification` | No body; pending notifications only |

Leave create/update body:

```json
{
  "leaveTypeId": "<guid>",
  "start": "2026-11-02",
  "end": "2026-11-06",
  "reason": "Annual leave"
}
```

Use `YYYY-MM-DD` dates. Reason is required, maximum 256 characters.
Employee identity comes from the token; do not send an employee ID.
Submission requires another active employee user authorized to approve leave.

## HR leave processing

| Method | Route | Query/body |
| --- | --- | --- |
| GET | `/processing/leave-applications` | `status=1&pageIndex=0&pageSize=20`; status 1 = Pending, 2 = Approved |
| GET | `/processing/leave-applications/{id}` | Application and preview |
| POST | `/processing/leave-applications/{id}/authorize` | `{ "decision": "approve", "remarks": "Approved." }`; decision: `approve` or `reject` |
| POST | `/processing/leave-applications/{id}/recall` | `{ "effectiveReturnDate": "2026-11-04", "remarks": "Early return." }` |

Pending review/approval requires permission **22017**. Approved review/recall requires **22018**.
Processing is HR-wide; self-approval is prohibited. Remarks: maximum 256 characters.

## Responses

Portal success (HTTP 200):

```json
{ "success": true, "message": "Request completed.", "data": {} }
```

Lists return `data: { PageIndex, PageSize, TotalCount, TotalPages, PageCollection }`.
Page index starts at 0; page size is 1-100. Balance history uses 10 records per page.
Preview returns `RequestedDays`, `CanSubmit`, `Error`, and `Cycles` inside `data`.

Error:

```json
{
  "success": false,
  "message": "...",
  "error": { "code": "...", "validationErrors": null },
  "correlationId": "..."
}
```

| Status | Meaning |
| --- | --- |
| 400 | Invalid input or leave rule violation |
| 401 | Invalid credentials or missing/invalid authentication |
| 403 | Unconfirmed account, missing/locked employee link, or insufficient permission |
| 404 | Application missing or belongs to another employee |
| 409 | Conflict, including an initial password change that no longer applies |
| 500/503 | Server failure; give the correlation ID to support |

Leave statuses: **1 Pending, 2 Approved, 4 Rejected, 8 Recalled, 16 Withdrawn**.
`NotificationPending` means notification queueing is pending, not that the application failed to save.
After a write times out, reload applications before retrying to avoid duplicates.
