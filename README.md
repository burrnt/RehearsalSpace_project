# RehearsalSpace

A web-based information system for renting rehearsal rooms. Clients browse rooms, check availability and book time slots; administrators manage rooms, equipment, schedules, payments and reports.

Built as a university coursework project (*Information Systems Design*, Computer Science, European University). The repository contains a working prototype; the full design documentation (requirements, data-flow and state models, architecture, database design, API, security, test plan) is in the written coursework.

## Features

**Client**
- Register and sign in (cookie-based sessions, hashed passwords)
- Browse and search rooms by date, time and number of people
- Create and cancel own bookings; price is calculated at booking time
- Edit own profile and password

**Administrator**
- Manage rooms, equipment, working hours and blocked periods
- Confirm or cancel bookings (controlled status transitions)
- Record payments and refunds, see the remaining balance
- Manage users and roles
- Report for a selected period with CSV export
- First-run setup creates the initial administrator account

## Booking rules enforced on the server

- Slots start and end on 30-minute steps, minimum duration 1 hour, within a single day
- Only future times, within the configured booking horizon and the studio working hours
- Number of people cannot exceed the room capacity
- No overlap with existing bookings or blocked periods (HTTP 409 on conflict)
- Duplicate protection: repeating a request with the same `RequestId` returns the existing result instead of creating a second booking or payment
- Every change runs in a single `Serializable` SQL transaction with an application lock, so two simultaneous requests for the same slot cannot both succeed

## Tech stack

| Layer | Technology |
|---|---|
| Backend | C#, ASP.NET Core (.NET 8), HTTP JSON API |
| Database | Microsoft SQL Server LocalDB, `Microsoft.Data.SqlClient` (9 tables) |
| Frontend | HTML, CSS, JavaScript (served from `wwwroot`) |
| Auth | Cookie authentication, roles `Client` / `Admin` |
| IDE | Visual Studio 2022 |

## Project structure

```
Program.cs                 API routes, authentication, authorization, error handling
Models/Domain.cs           Entities and request models
Services/StateStore.cs     Booking rules (time, capacity, availability)
Services/SqlStateStore.cs  SQL storage, transactions, saving changes
wwwroot/                   User interface (screens, forms, navigation)
appsettings.example.json   Configuration template
```

## Main API endpoints

| Endpoint | Access | Purpose |
|---|---|---|
| `POST /api/setup` | First run | Create the first administrator |
| `GET /api/session` | Any | Current user and studio settings |
| `POST /api/bookings` | Client | Create a booking |
| `POST /api/bookings/{id}/cancel` | Owner / Admin | Cancel a booking |
| `POST /api/admin/bookings/{id}/status` | Admin | Change booking status |
| `POST /api/admin/bookings/{id}/payments` | Admin | Record payment or refund |
| `GET /api/admin/report?from=&to=` | Admin | Report for a period |

Errors use meaningful status codes: `401` not signed in, `403` forbidden, `404` not found, `409` slot conflict, `422` validation/rule violation.

## Getting started

**Requirements:** Windows, Visual Studio 2022 (ASP.NET and web development workload), .NET SDK 8, SQL Server LocalDB.

1. Clone the repository and open `RehearsalSpace.sln`.
2. Copy `appsettings.example.json` to `appsettings.json` and set your connection string, for example:
   ```json
   "ConnectionStrings": {
     "StudioDatabase": "Data Source=(LocalDB)\\MSSQLLocalDB;AttachDbFilename=\"C:\\path\\to\\RehearsalSpaceDb.mdf\";Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=15;"
   }
   ```
3. Build and run (F5). The app opens at `http://localhost:5178`.
4. On the first run, if there are no users, the app asks you to create the administrator. Then configure the studio, working hours, rooms and equipment in the admin section. Clients register on their own.

**Quick check:** open the catalog, register a client, book a free slot, and verify that the booking appears in the list.

## Testing

The coursework defines a test plan with traceability to the requirements (FR-01 – FR-10, NFR-01 – NFR-06):
- positive and negative cases for every functional requirement (catalog, registration, search, booking, cancellation, status changes, admin operations, payments, reports, profile and access control)
- security checks (unauthorized access, access to another user's booking, no secrets in API responses)
- reliability checks (two simultaneous bookings of the same slot, rollback on a transaction error, repeated requests)
- boundary cases (empty name, past time, capacity limit)

## Known limitations

- Payments are recorded manually by the administrator; there is no bank or payment-gateway integration
- No email or calendar integrations
- The local profile uses HTTP; HTTPS must be configured for network deployment
- Secondary text contrast measured at 4.22:1, below the WCAG 2.1 AA target of 4.5:1 (primary text: 12.84:1); planned fix is a darker secondary text colour

## Author

Oleksandr Pohorilyi — 4th-year Computer Science student.
