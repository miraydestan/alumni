# Alumni Tracking System

## About the Project

The **Alumni Tracking System** is a web application developed for a university Web Programming course. It provides user management, public announcements, announcement administration, job postings and applications, a REST API, structured request/error logging, and custom 404/5xx error handling. PostgreSQL is used for persistent storage through Entity Framework Core.

## 🌐 Live Demo

**ALUMNI – University Alumni Network**

The application is deployed and publicly accessible:

🔗 **Live Website:** https://alumni-9j42.onrender.com/

You can visit the live application to explore its features and user interface.
## Technology Stack

- **Framework:** ASP.NET Core 9 (`net9.0`)
- **Architecture:** MVC with Razor Views, Web API controllers, OutServices (`Mailing` & `Media`), and custom middleware
- **Database:** PostgreSQL 17 (`postgres:17-alpine`)
- **ORM and provider:** Entity Framework Core and Npgsql
- **Outbound Mailing:** MailKit (`5.0.0`) via Mailtrap Email Sandbox SMTP (STARTTLS + authentication)
- **Cloud Media Storage:** Cloudinary (`CloudinaryDotNet` `1.29.3`) for user profile pictures
- **API documentation:** Swagger / OpenAPI
- **Logging:** Built-in `ILogger` Console logging, `RequestLoggingMiddleware`, and `FileErrorLoggerProvider` (`logs/error.logs`)
- **UI:** Razor, HTML, CSS, Bootstrap 5
- **Testing:** xUnit (`tests/Alumni.Tests`) with EF Core InMemory and local mock SMTP/media testing
- **Infrastructure:** Docker Compose (`db` PostgreSQL service and `app` container service)
- **Version control:** Git and GitHub

## Architecture and Data Flow

Incoming requests pass through the ASP.NET Core middleware pipeline before reaching MVC or Web API controllers and PostgreSQL via `AlumniDbContext`.

```text
Browser / API Client
        |
        v
Swagger / Static Files / HTTPS Redirection
        |
        v
RequestLoggingMiddleware        --> Logs "time method route restype status duration" to Console
        |
        v
ServerErrorGuardianMiddleware   --> Catches unhandled exceptions / 5xx, logs error & returns safe JSON 500
        |
        v
NotFoundGuardianMiddleware      --> Returns JSON 404 with reason for API / JSON requests
        |
        v
MVC 404 Re-Execution (non-API)  --> Re-executes /Home/NotFound (Views/Shared/NotFound.cshtml) on 404
        |
        v
ASP.NET Core Routing -> Authentication -> Authorization -> Controllers
        |
        v
AlumniDbContext (EF Core + Npgsql) --> PostgreSQL Database

Server Errors (ILogger LogLevel >= Error) --> Console + logs/error.logs (FileErrorLoggerProvider)
```

- **MVC requests:** Controllers return Razor Views for browser pages. Invalid non-API URLs or MVC `NotFound()` results render the custom `"404 – Page Not Found"` page (`Views/Shared/NotFound.cshtml`) with HTTP status `404`.
- **API requests:** `[ApiController]` endpoints return JSON responses. Unmatched `/api/*` endpoints (or requests with `Accept: application/json`) receive structured JSON `404` responses from `NotFoundGuardianMiddleware`, while matched `[ApiController]` actions returning `NotFound()` continue returning standard `ProblemDetails` JSON.

## Layers

The repository is structured as a single ASP.NET Core 9 web application project (`Alumni.csproj`, `net9.0`, SDK `Microsoft.NET.Sdk.Web`) rather than a multi-project solution, accompanied by an automated test project (`tests/Alumni.Tests/Alumni.Tests.csproj`). There are no separate Business/Service, Repository, or Domain class-library projects; instead, responsibilities are organized into logical layers by directory and namespace inside the `Alumni` project:

| Layer | Project Locations | Namespace(s) | Responsibility |
|---|---|---|---|
| **Host, Composition & Configuration** | `Program.cs`, `Alumni.csproj`, `appsettings.json`, `appsettings.Development.json`, `.env` / `.env.example`, `Properties/launchSettings.json` | Top-level (`Program.cs`) | Application entry point and composition root. Loads `.env` overrides (and re-registers environment variables in `IConfiguration`), builds the PostgreSQL connection string (`NpgsqlConnectionStringBuilder`), registers DI services (`AlumniDbContext`, `IPasswordHasher<User>`, `MailtrapOptions`, `IEmailSender` -> `SmtpEmailSender`, `CloudinaryOptions`, `IImageStorageService` -> `CloudinaryImageStorageService`, Cookie Auth `Alumni.Auth`, MVC/API controllers, `IHttpContextAccessor`, `FileErrorLoggerProvider`, OpenAPI/Swagger), configures the HTTP middleware pipeline and routes, runs startup migrations (`MigrateAsync()`), and invokes `DatabaseSeeder.SeedAsync(...)`. |
| **Presentation (Views & Static Assets)** | `Views/` (`Account/`, `Admin/`, `Announcement/`, `AnnouncementAdmin/`, `Home/`, `JobPosting/`, `User/`, `Shared/`), `wwwroot/` (`css/`, `images/`) | Razor Views (`@using Alumni` in `Views/_ViewImports.cshtml`) | Server-rendered HTML UI for browser clients. Provides shared layouts (`Views/Shared/_Layout.cshtml`, `Views/Admin/_AdminLayout.cshtml`), role-aware navigation, forms with anti-forgery tokens, public/member/admin pages, the custom 404 view (`Views/Shared/NotFound.cshtml`), and static stylesheets/images. |
| **Controllers (MVC & Web API Entry / Application Logic)** | `Controllers/` | `Alumni.Controllers` | Handles incoming HTTP requests and currently hosts application/business logic, validation, authorization (`[Authorize]`), ownership checks, and direct EF Core queries. Includes 7 MVC controllers (`AccountController`, `AdminController`, `AnnouncementAdminController`, `AnnouncementController`, `HomeController`, `JobPostingController`, `UserController`) and 5 Web API / utility controllers (`ApiUserController`, `ApiJobController`, `ApiApplicationController`, `HealthController`, `AlumniController`). |
| **Models (Entities, ViewModels & API DTOs)** | `Models/`, `Models/Admin/` | `Alumni.Models`, `Alumni.Models.Admin` | Defines persisted domain entities (`User`, `UserToken`, `Announcement`, `JobPosting`, `Application`), MVC form/dashboard ViewModels (`LoginViewModel`, `RegisterViewModel`, `EditProfileViewModel`, `ForgotPasswordViewModel`, `ResetPasswordViewModel`, `ResendVerificationViewModel`, `VerifyEmailResultViewModel`, `AdminDashboardViewModel`, `AdminMailTestViewModel`, `AdminUserCreateViewModel`, `AdminUserEditViewModel`, `AdminUserDetailsViewModel`), and Web API request DTOs (`CreateUserRequest`, `UpdateUserRequest` in `ApiUserRequests.cs`, `CreateJobPostingRequest`, `CreateApplicationRequest`). Legacy static stores (`UserStore`, `AnnouncementStore`) remain in `Models/` but are unused by active controllers. |
| **Data Access & Persistence** | `Data/`, `Data/Factories/`, `Data/Seeders/`, `Migrations/` | `Alumni.Data`, `Alumni.Data.Factories`, `Alumni.Data.Seeders`, `Alumni.Migrations` | Manages PostgreSQL persistence via EF Core and Npgsql. `AlumniDbContext` maps `Users` (including `IsEmailVerified`, `profile_image_url`, `profile_image_public_id`), `user_tokens` (hashed single-use tokens with `DeleteBehavior.Cascade`), `Announcements`, `job_postings`, and `applications`, unique indexes, and `DeleteBehavior.Restrict` foreign keys. `Migrations/` holds versioned schema migrations and `AlumniDbContextModelSnapshot`. `Data/Factories/` (`UserFactory`, `AnnouncementFactory`, `JobPostingFactory`) and `Data/Seeders/DatabaseSeeder` provide idempotent startup seeding and `ADMIN_EMAIL` / `Admin:Email` administrator role verification. |
| **Outbound Services (Mailing & Media)** | `OutServices/Mailing/`, `OutServices/Media/` | `Alumni.OutServices.Mailing`, `Alumni.OutServices.Media` | Encapsulates outbound communication with external services behind clean abstractions. `Mailing` provides Mailtrap SMTP delivery (`IEmailSender`, `SmtpEmailSender`, `MailtrapOptions`, `AccountEmailTemplates`) backed by `MailKit` (`5.0.0`). `Media` provides Cloudinary cloud profile-image storage (`IImageStorageService`, `CloudinaryImageStorageService`, `CloudinaryOptions`, `ProfileImageValidation`) backed by `CloudinaryDotNet` (`1.29.3`). |
| **Cross-Cutting Infrastructure (Middleware & Logging)** | `Middleware/`, `Logging/` | `Alumni.Middleware`, `Alumni.Logging` | Intercepts HTTP pipeline behavior and persists server errors across the application. `RequestLoggingMiddleware` times and logs completed requests; `ServerErrorGuardianMiddleware` catches unhandled exceptions/unstarted `5xx` responses (while treating client-aborted requests cleanly as `499`) and returns safe JSON; `NotFoundGuardianMiddleware` formats JSON `404` responses; `FileErrorLoggerProvider` (`ILoggerProvider`) writes sanitized `Error`/`Critical` logs with HTTP request context to `logs/error.logs`. |

### Layer Interactions

```text
Program.cs (Composition Root, DI, Pipeline, Startup Migrate & Seed)
  |
  +--> Alumni.Middleware (RequestLogging -> ServerErrorGuardian -> NotFoundGuardian)
  |      |
  |      v
  |    Alumni.Controllers (MVC & Web API Controllers)
  |      |-- binds/validates --> Alumni.Models & Alumni.Models.Admin (ViewModels / DTOs / Entities)
  |      |-- renders ----------> Views/ + wwwroot/ (MVC responses) or JSON (API responses)
  |      |-- queries/writes ---> Alumni.Data (AlumniDbContext -> Npgsql -> PostgreSQL)
  |      |-- sends emails -----> Alumni.OutServices.Mailing (IEmailSender -> SmtpEmailSender -> Mailtrap SMTP)
  |      |-- manages avatars --> Alumni.OutServices.Media (IImageStorageService -> CloudinaryImageStorageService -> Cloudinary)
  |
  +--> Startup Seeding: Program.cs -> Alumni.Data.Seeders (DatabaseSeeder)
  |      |-- reads seeds ------> Alumni.Data.Factories (User/Announcement/JobPostingFactory)
  |      |-- persists via -----> Alumni.Data (AlumniDbContext) & Alumni.Migrations
  |
  +--> Cross-Cutting Logging: ILogger -> Console + Alumni.Logging (FileErrorLoggerProvider -> logs/error.logs)
```

- **Request flow:** Every request passes through `Alumni.Middleware` and ASP.NET Core routing, authentication, and authorization before reaching `Alumni.Controllers`.
- **Direct controller-to-data access:** Because there is no separate Business Service or Repository layer, controllers inject `AlumniDbContext` directly (alongside `IPasswordHasher<User>` and `IConfiguration` where needed, such as `AccountController`, `AdminController`, `UserController`, and `ApiUserController`) to enforce business rules and execute EF Core queries.
- **Outbound services boundary:** `Alumni.OutServices.Mailing` isolates SMTP transport behind `IEmailSender` (injected by `AccountController` and `AdminController`), and `Alumni.OutServices.Media` isolates Cloudinary image storage behind `IImageStorageService` (injected by `AccountController`, `AdminController`, and `ApiUserController`). Both are registered in DI (`Program.cs`) without coupling controllers to `MailKit` or `CloudinaryDotNet`.
- **Model boundary:** MVC controllers accept and return ViewModels (`Alumni.Models`, `Alumni.Models.Admin`) or entities to Razor Views in `Views/`, while `[ApiController]` classes bind JSON request DTOs (`CreateUserRequest`, `UpdateUserRequest`, `CreateJobPostingRequest`, `CreateApplicationRequest`) and return JSON responses.
- **Startup lifecycle:** `Program.cs` runs pending migrations from `Alumni.Migrations` via `AlumniDbContext.Database.MigrateAsync()` and then runs `DatabaseSeeder.SeedAsync(...)`, which pulls seed objects from `Alumni.Data.Factories` and saves them through `AlumniDbContext`.
- **Error observability:** Exceptions and `Error`/`Critical` logs raised during startup, request processing, or outbound service calls are routed through `ILogger` to both the console logger and `FileErrorLoggerProvider` (`logs/error.logs`).

## Out Services – Mailing

### Overview and Directory Structure

Outbound SMTP email delivery is implemented in the `Alumni.OutServices.Mailing` namespace using **MailKit (`5.0.0`)** and configured for **Mailtrap Email Sandbox** (STARTTLS + SMTP authentication).

```text
OutServices/
└── Mailing/
    ├── AccountEmailTemplates.cs  # Branded HTML email templates for verification & password reset
    ├── IEmailSender.cs           # Asynchronous outbound HTML email abstraction
    ├── MailtrapOptions.cs        # Strongly typed SMTP configuration ("Mailtrap" section)
    └── SmtpEmailSender.cs        # MailKit SMTP implementation (STARTTLS, auth, disposal, safe logging)

tests/
└── Alumni.Tests/
    ├── Alumni.Tests.csproj
    ├── Account/
    │   └── AccountEmailWorkflowsTests.cs  # Registration verification, resend, forgot/reset password & token lifecycle tests
    ├── Admin/
    │   └── AdminMailTestTests.cs          # Admin Mail Test authorization, anti-forgery, recipient resolution, and feedback tests
    └── Mailing/
        └── SmtpEmailSenderTests.cs        # Config binding, DI, validation, mock ISmtpClient, and local STARTTLS SMTP tests
```

### Interfaces, Implementations & DI Registration

- **`IEmailSender` (`OutServices/Mailing/IEmailSender.cs`):** Defines `Task SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)` for sending asynchronous HTML emails.
- **`MailtrapOptions` (`OutServices/Mailing/MailtrapOptions.cs`):** Strongly typed options bound from the `"Mailtrap"` configuration section (`MailtrapOptions.SectionName`), with safe defaults for Mailtrap Email Sandbox (`Host = "sandbox.smtp.mailtrap.io"`, `Port = 2525`, `FromName = "Alumni Tracking System"`, `TimeoutMilliseconds = 15000`).
- **`SmtpEmailSender` (`OutServices/Mailing/SmtpEmailSender.cs`):**
  - Validates recipient address, subject, HTML body, and all required `MailtrapOptions` (`Host`, `Port`, `Username`, `Password`, `FromEmail`) before opening a network connection.
  - Builds a `MimeMessage` with `BodyBuilder.HtmlBody` and sends it using `MailKit.Net.Smtp.SmtpClient` (`SendRequest`).
  - Connects with `SecureSocketOptions.StartTls`, authenticates via SMTP `AuthenticateAsync`, disconnects cleanly in a `finally` block, and disposes the `ISmtpClient` via `using`.
  - Handles `AuthenticationException`, `SmtpCommandException`, `SmtpProtocolException`, and network/timeout errors by logging only non-sensitive metadata (host, port, status/error type) and throwing a clear `InvalidOperationException`. Passwords, usernames, subjects, and email bodies are never logged.
- **Dependency Injection (`Program.cs`):**
  - `Program.cs` calls `builder.Configuration.AddEnvironmentVariables()` after loading `.env` so `Mailtrap__*` keys from either `.env` or OS/Docker environment variables bind seamlessly into `IConfiguration`.
  - Registers `builder.Services.Configure<MailtrapOptions>(builder.Configuration.GetSection(MailtrapOptions.SectionName))` and `builder.Services.AddScoped<IEmailSender, SmtpEmailSender>()`.
  - Application startup and existing authentication/registration workflows remain unaffected when Mailtrap credentials are not configured; missing keys are reported clearly only when `SendEmailAsync` is called.
- **Current Application Integration Scope:** `AdminController` injects `IEmailSender` for the Administrator-only **Mail Test** page (`/Admin/MailTest`), and `AccountController` injects `IEmailSender` for registration email verification (`/Account/VerifyEmail`, `/Account/ResendVerification`) and forgot/reset password workflows (`/Account/ForgotPassword`, `/Account/ResetPassword`) backed by hashed, single-use, time-limited tokens in `user_tokens` (`UserToken`). No public or unauthenticated mail test endpoint is exposed.

### Mailtrap SMTP Configuration & Environment Variables

Non-secret defaults (`Host`, `Port`, `FromName`) live in `appsettings.json` under the `"Mailtrap"` section. Credentials must **never** be committed to `appsettings.json`, `appsettings.Development.json`, source code, or `README.md`. Provide them via environment variables or a local `.env` file (excluded from Git by `.gitignore` and mirrored by `.env.example` and `docker-compose.yml`):

| Environment Variable | Configuration Key | Required | Example / Default |
|---|---|---|---|
| `Mailtrap__Host` | `Mailtrap:Host` | Yes | `sandbox.smtp.mailtrap.io` |
| `Mailtrap__Port` | `Mailtrap:Port` | Yes | `2525` |
| `Mailtrap__Username` | `Mailtrap:Username` | Yes | *(from Mailtrap Email Sandbox SMTP settings)* |
| `Mailtrap__Password` | `Mailtrap:Password` | Yes | *(from Mailtrap Email Sandbox SMTP settings)* |
| `Mailtrap__FromEmail` | `Mailtrap:FromEmail` | Yes | `noreply@alumni.edu.tr` |
| `Mailtrap__FromName` | `Mailtrap:FromName` | No | `Alumni Tracking System` |

### Testing Emails with Mailtrap Email Sandbox

1. **Run automated unit and local mock-SMTP tests (no external credentials required):**
   ```powershell
   dotnet test tests/Alumni.Tests/Alumni.Tests.csproj
   ```
   This suite verifies `MailtrapOptions` binding from environment variables, DI resolution of `IEmailSender`, missing/invalid configuration error handling, secret-safe logging, MIME construction, and an end-to-end `MailKit` `SmtpClient` send over a local in-process STARTTLS mock SMTP server.

2. **Perform a manual end-to-end check through the Admin Panel and Mailtrap Email Sandbox:**
   - Sign in to [Mailtrap](https://mailtrap.io/), open **Email Testing -> Inboxes -> My Inbox**, and copy your SMTP `Username` and `Password` (Host: `sandbox.smtp.mailtrap.io`, Port: `2525`, STARTTLS).
   - Add the `Mailtrap__*` keys to your local `.env` file (based on `.env.example`) or set them in your local shell environment. Do not commit `.env`.
   - Start the application, sign in with an `Administrator` account, and navigate to **Admin Panel -> Mail Test** (`/Admin/MailTest`).
   - Confirm your authenticated administrator email address is shown as the recipient and click **Send Test Email** (`POST /Admin/MailTest`, protected by `[Authorize(Roles = "Administrator")]` and `[ValidateAntiForgeryToken]`).
   - Confirm the success notification appears and inspect the captured HTML message (`Alumni System – Mailtrap Test Email`) inside your Mailtrap Email Sandbox Inbox.

## Out Services – Cloudinary (Profile Pictures)

Cloud-based profile picture storage and management is implemented in `OutServices/Media/` (`Alumni.OutServices.Media`) using the official **`CloudinaryDotNet` (`1.29.3`)** SDK.

- **Components:**
  - `IImageStorageService` (`OutServices/Media/IImageStorageService.cs`): Outbound media abstraction (`UploadProfileImageAsync`, `DeleteImageAsync`).
  - `CloudinaryOptions` (`OutServices/Media/CloudinaryOptions.cs`): Strongly typed configuration bound from the `"Cloudinary"` section in `appsettings.json` (`ProfilePicturesFolder`, `MaxFileSizeBytes`) and the `CLOUDINARY_CLOUD_NAME`, `CLOUDINARY_API_KEY`, and `CLOUDINARY_API_SECRET` environment variables (loaded from `.env` or host/Docker environment via `Program.cs`).
  - `ProfileImageValidation` (`OutServices/Media/ProfileImageValidation.cs`): Enforces a 5 MB limit, extension allowlist (`.jpg`, `.jpeg`, `.png`, `.webp`), and binary magic-byte header verification without trusting client filenames or MIME headers; generates safe server-side filenames.
  - `CloudinaryImageStorageService` (`OutServices/Media/CloudinaryImageStorageService.cs`): Uploads face-cropped 400×400 square avatars (`alumni/profile-pictures`) over HTTPS (`SecureUrl`), deletes replaced/removed assets by `PublicId`, and logs only non-sensitive metadata.
- **Profile Integration & Safe Replacement:**
  - Authenticated users upload, replace, or remove their own profile picture from `/Account/EditProfile` (`Views/Account/EditProfile.cshtml`) with live client-side preview and automatic default-avatar fallback on `/Account/Profile` and `/User/Details/{id}`.
  - Target account identity is resolved strictly from `ClaimTypes.NameIdentifier` (`[Authorize]` + `[ValidateAntiForgeryToken]` + `[BindNever]` on `UserId` and `CurrentProfileImageUrl`).
  - Persisted on `Users` via nullable columns `profile_image_url` and `profile_image_public_id` (`AddUserProfileImageFields` migration); previous Cloudinary images are deleted only after PostgreSQL updates succeed, and newly uploaded images are rolled back if DB saving fails.
- **Required Environment Variables (never commit real values):** `CLOUDINARY_CLOUD_NAME`, `CLOUDINARY_API_KEY`, `CLOUDINARY_API_SECRET` (documented with placeholders in `.env.example` and passed through `docker-compose.yml`).

## Current Features

- **Authentication & Authorization:** Cookie-based authentication (`Alumni.Auth`), PBKDF2-SHA256 password hashing (`IPasswordHasher<User>`), self-registration with email verification (`/Account/Register`, `/Account/VerifyEmail`, `/Account/ResendVerification`), self-service forgot/reset password (`/Account/ForgotPassword`, `/Account/ResetPassword`), login/logout (`/Account/Login`, `POST /Account/Logout`), personal profile management with Cloudinary avatar uploads (`/Account/Profile`, `/Account/EditProfile`), and role-based access control (`Administrator`, `Alumni`, `Student`) across both MVC and Web API controllers.
- **Admin Panel:** Dedicated administration portal (`/Admin`, `/Admin/Users`, `/Admin/MailTest`) with executive dashboard statistics, full user CRUD with role management, safety guards, Cloudinary avatar cleanup on user deletion, Mailtrap SMTP diagnostics, plus Announcement Administration (`/AnnouncementAdmin`).
- **User management:** Public Alumni directory (`/User`, `/users`, `/User/Details/{id}`) displaying uploaded profile pictures or monogram fallbacks, Administrator-protected write actions, and role/ownership-protected REST API (`/api/users`).
- **Announcements:** Public announcement list and details pages (`/Announcement`, `/Announcement/Details/{id}`).
- **Announcement administration:** Create, view, edit, and delete announcements (`/AnnouncementAdmin`, Administrator only).
- **Job postings and applications:** Public job listings (`/JobPosting`, `/jobs`), Alumni job management (`/JobPosting/MyJobPostings`, `/JobPosting/ApplicationsReceived`), Student applications (`/JobPosting/MyApplications`, `POST /JobPosting/Apply/{id}`), and authenticated role/ownership-scoped REST API endpoints (`/api/users/{id}/jobs`, `/api/users/{id}/applications`, `/api/jobs/{id}/applications`, `/api/applications`).
- **Health and utility endpoints:** `/api/health`, `/hello`, `/hello/miray`, and `/sum/{number1}/{number2}`.
- **Swagger UI:** `/api/swagger` (with `/swagger` redirecting to `/api/swagger`).
- **Request Logger Middleware (`Middleware/RequestLoggingMiddleware.cs`):** Measures request duration with `Stopwatch` and logs every completed MVC and Web API request once to the console in the format `HH:mm:ss METHOD /route restype STATUS DURATIONms`.
- **5xx Guardian Middleware (`Middleware/ServerErrorGuardianMiddleware.cs`):** Catches unhandled exceptions and unstarted `5xx` responses, logs full error details server-side, returns a safe JSON `500` response (`statusCode`, `title`, `reason`, `path`) without exposing stack traces or credentials, and handles client-aborted requests (`HttpContext.RequestAborted`) cleanly as status `499`.
- **404 Guardian Middleware (`Middleware/NotFoundGuardianMiddleware.cs`):** Intercepts unstarted `404` responses on API requests (or `Accept: application/json`) and returns a structured JSON error payload (`statusCode`, `title`, `reason`, `path`).
- **Generic MVC 404 Page (`Views/Shared/NotFound.cshtml` via `HomeController.PageNotFound`):** Displays a Bootstrap-styled `"404 – Page Not Found"` view with a **Back to Home** button (`href="/"`) for invalid browser/MVC requests while preserving JSON `404` responses for API clients.
- **File Error Logging (`Logging/FileErrorLoggerProvider.cs`):** Hooks into `ILogger` (`ILoggerProvider`) to automatically create `logs/` and persist server-side error logs (`LogLevel.Error` / `LogLevel.Critical`) into `logs/error.logs` with thread-safe appends and credential sanitization, alongside existing console logging.
- **Database migrations and seeding:** EF Core migrations (`InitialCreate`, `AddJobPostings`, `AddApplications`, `AddBilingualAnnouncementFields`, `AddUserAuthenticationAndRoles`, `AddEmailVerificationAndPasswordResetTokens`, `AddUserProfileImageFields`) in `Migrations/`, and `DatabaseSeeder` inserting initial users (with hashed passwords), announcements, and job postings when tables are empty.

The active CRUD controllers use dependency-injected `AlumniDbContext` and persist changes to PostgreSQL. `Models/UserStore.cs` and `Models/AnnouncementStore.cs`, if still present in the repository, should not be described as the active storage mechanism for these controllers.

## Authentication & Authorization

The application uses ASP.NET Core Cookie Authentication and role-based authorization backed by PostgreSQL (`Users` table via `AlumniDbContext`) and `IPasswordHasher<User>`.

### Authentication

- **Cookie Authentication (`Program.cs`):** Configured with `CookieAuthenticationDefaults.AuthenticationScheme` (`Alumni.Auth` cookie), `HttpOnly = true`, `SameSite = SameSiteMode.Lax`, `SecurePolicy = CookieSecurePolicy.SameAsRequest`, and a 7-day sliding expiration (`ExpireTimeSpan = TimeSpan.FromDays(7)`, `SlidingExpiration = true`). Custom `CookieAuthenticationEvents` (`OnRedirectToLogin` and `OnRedirectToAccessDenied`) return structured JSON `401 Unauthorized` and `403 Forbidden` responses for `/api/*` (or `Accept: application/json`) requests instead of HTML redirects.
- **Middleware Pipeline Order:** `Program.cs` executes `app.UseRouting()`, followed by `app.UseAuthentication()`, followed by `app.UseAuthorization()`, before mapping MVC and API endpoints.
- **Login Flow (`GET`/`POST /Account/Login`, `/login`):** `AccountController.Login` validates submitted credentials using `LoginViewModel` and `[ValidateAntiForgeryToken]`, performs case-insensitive email matching via EF Core, and verifies passwords against `User.PasswordHash` using `IPasswordHasher<User>.VerifyHashedPassword`.
- **Session Claims & Security:** On successful sign-in, `HttpContext.SignInAsync` issues a signed cookie containing `ClaimTypes.NameIdentifier`, `ClaimTypes.Name`, `ClaimTypes.Email`, and `ClaimTypes.Role` (with optional persistent sessions via `RememberMe`). Invalid logins return a generic error message to prevent user enumeration, return URLs are validated with `Url.IsLocalUrl` to prevent open redirects, and `User.PasswordHash` is decorated with `[JsonIgnore]`.

### Registration, Email Verification & Password Reset

- **Self-Registration (`GET`/`POST /Account/Register`, `/register`):** Handled by `AccountController.Register` and `RegisterViewModel`.
- **Validation & Hashing:** Uses HTML5 form validation attributes together with server-side DataAnnotations and controller validation for Full Name, Email Address, Password, Confirm Password, and User Type, rejects case-insensitive duplicate emails, and stores only salted PBKDF2-SHA256 password hashes produced by `IPasswordHasher<User>`.
- **Role Restriction:** Self-registration is limited to `Alumni` and `Student` roles (default `Alumni`). Attempts to register as `Administrator` or with the reserved `ADMIN_EMAIL` address are explicitly rejected server-side. Form submission is protected with `[ValidateAntiForgeryToken]`.
- **Email Verification (`GET /Account/VerifyEmail`, `GET`/`POST /Account/ResendVerification`):** Newly self-registered users are saved with `IsEmailVerified = false`, and a cryptographically random 256-bit single-use token (stored as a SHA-256 hash in `user_tokens`, valid for 24 hours) is emailed via `IEmailSender`. `AccountController.Login` verifies passwords first and then requires `IsEmailVerified == true` before issuing an authentication cookie (seeded and admin-created accounts default to `IsEmailVerified = true`). Resending verification invalidates prior unused tokens and returns a non-enumerating confirmation message.
- **Forgot & Reset Password (`GET`/`POST /Account/ForgotPassword`, `GET`/`POST /Account/ResetPassword`):** Authenticated recovery uses single-use 30-minute hashed `PasswordReset` tokens emailed via `IEmailSender` (never emailing passwords), always returns a generic non-enumerating confirmation message on `ForgotPassword`, validates tokens on both `GET` and `POST`, updates `PasswordHash`, and invalidates the token after reset. Production links enforce `https://` (supporting optional `APP_BASE_URL` / `App:BaseUrl`).

### Logout

- **Sign-Out (`POST /Account/Logout`, `/logout`):** Implemented strictly as an anti-forgery-protected `POST` action (`[ValidateAntiForgeryToken]`) in `AccountController.Logout`.
- Calls `HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)` to clear the `Alumni.Auth` cookie, sets a confirmation notification in `TempData`, and redirects to `/`. Direct `GET /Account/Logout` requests safely redirect to `/`.

### User Roles

The system supports three authenticated roles stored in `Users.Role` and issued in `ClaimTypes.Role`:

- **`Student`:** Authenticated student member who can browse announcements and job opportunities, submit job applications, review their own application history (`/JobPosting/MyApplications`), and manage their own profile.
- **`Alumni`:** Authenticated graduate member who can browse announcements and job opportunities, create and manage their own job postings (`/JobPosting/MyJobPostings`), view applications received on their postings (`/JobPosting/ApplicationsReceived`), and manage their own profile.
- **`Administrator`:** Institutional administrator with access to the Admin Panel (`/Admin`), User Management (`/Admin/Users`), Announcement Management (`/AnnouncementAdmin`), and their own profile.

### Role-Based Access Control

Access restrictions are enforced server-side with ASP.NET Core `[Authorize]` attributes rather than relying on UI link visibility:

| Area / Endpoint | Controller & Action | Authorization Rule |
|---|---|---|
| `/Admin`, `/Admin/Users`, User CRUD | `AdminController` | `[Authorize(Roles = "Administrator")]` |
| `/AnnouncementAdmin` | `AnnouncementAdminController` | `[Authorize(Roles = "Administrator")]` |
| `/User/Create`, `/User/Edit/{id}`, `/User/Delete/{id}`, `POST /users` | `UserController` write actions | `[Authorize(Roles = "Administrator")]` + `[ValidateAntiForgeryToken]` |
| `/JobPosting/MyApplications`, `POST /JobPosting/Apply/{id}` | `JobPostingController` Student actions | `[Authorize(Roles = "Student")]` (blocks self-application & duplicates) |
| `/JobPosting/MyJobPostings`, `POST /JobPosting/Create`, `/JobPosting/ApplicationsReceived` | `JobPostingController` Alumni actions | `[Authorize(Roles = "Alumni")]` (owner-scoped via `NameIdentifier`) |
| `/Account/Profile`, `/Account/EditProfile` | `AccountController.Profile` / `EditProfile` | `[Authorize]` (any authenticated role; self-only via `NameIdentifier`) |
| `GET/POST/DELETE /api/users`, `PUT/PATCH/GET /api/users/{id}` | `ApiUserController` | `[Authorize]` (`Administrator` for listing/create/delete; `Administrator` or self for single-user read/update; non-admins cannot alter roles and must verify `CurrentPassword` to change password; self-updates refresh auth cookie claims) |
| `GET/POST /api/users/{id}/jobs`, `GET /api/users/{id}/applications` | `ApiUserController` | Role + ownership verified (`Alumni`/`Administrator` for jobs, target user must have `Alumni` role on `POST`; `Student`/`Administrator` for applications; `403` on ID mismatch) |
| `GET/POST /api/jobs/{id}/applications`, `GET/POST /api/applications` | `ApiJobController`, `ApiApplicationController` | `[Authorize]` + role/ownership checks (`Student` only for `POST` applications; `Alumni` owner / `Student` applicant / `Administrator` for reads) |

- **Redirects & API Status Codes:** Unauthenticated browser requests to protected MVC endpoints are redirected to `/Account/Login` (`LoginPath`), while authenticated users lacking the required role are redirected to `/Account/AccessDenied` (`AccessDeniedPath`, HTTP `403`). Unauthenticated or unauthorized `/api/*` requests receive JSON `401 Unauthorized` or `403 Forbidden` responses.
- **Applicant Privacy:** On `/JobPosting/Applications/{id}`, full applicant details are visible only to the posting's `Alumni` owner or an `Administrator`; other authenticated users can view only their own application record.

### Admin Panel

- **Route & Layout:** Accessible at `/Admin` (`AdminController`) using the dedicated responsive administration layout (`Views/Admin/_AdminLayout.cshtml`, loaded with Bootstrap 5 CDN and `~/css/site.css`).
- **Executive Dashboard (`/Admin`):** Displays live database statistics (total users, alumni, students, administrators, announcements, job postings, and career applications) along with recent user registrations.
- **User Management CRUD (`/Admin/Users`):** Provides search and role filtering plus Create (`/Admin/Users/Create`), Details (`/Admin/Users/Details/{id}`), Edit with optional password reset and role updates (`/Admin/Users/Edit/{id}`), and Delete confirmation (`/Admin/Users/Delete/{id}`).
- **Mail Test (`/Admin/MailTest`):** Accessible from the Admin Panel sidebar (**System Tools -> Mail Test**) and Dashboard quick actions. Lets an authenticated `Administrator` trigger an anti-forgery-protected `POST` test email via `IEmailSender` strictly to their own authenticated email address (no arbitrary recipient input is accepted), displaying friendly success/error feedback without exposing SMTP credentials or raw exception details, so the captured message can be inspected in the Mailtrap Email Sandbox Inbox.
- **Safety Guards:** Prevents administrators from revoking their own `Administrator` role, prevents self-deletion, refreshes the authentication cookie when an administrator updates their own profile, and blocks deletion of users with active job postings or applications in accordance with the database `ON DELETE RESTRICT` constraints.

### Dynamic Navigation

The shared navigation bar in `Views/Shared/_Layout.cshtml` adapts automatically using `User.Identity.IsAuthenticated` and `User.IsInRole(...)` (with active-page highlighting, Bootstrap icons, user name + role pill badge, and `TR | EN` bilingual support):

- **Guests (Not Logged In):** Home, Announcements, Alumni, Login, Register.
- **Students:** Home, Announcements, Alumni, Job Opportunities, My Applications, My Profile, Logout.
- **Alumni:** Home, Announcements, Alumni, Job Opportunities, My Job Postings, Applications Received, My Profile, Logout.
- **Administrators:** Home, Admin Dashboard, User Management, Announcement Management, My Profile, Logout.

### User Profile

- **My Profile (`/Account/Profile`, `/profile`):** Displays the authenticated user's persisted information from PostgreSQL (`Id`, `Name`, `Email`, `Role`, and uploaded Cloudinary `ProfileImageUrl` with a default avatar fallback) alongside a role-specific personal dashboard (recent application history for Students, published job postings and applicant counts for Alumni, and governance shortcuts for Administrators). Uploaded avatars also appear in the Alumni Directory (`/User`) and member detail pages (`/User/Details/{id}`).
- **Edit Profile (`/Account/EditProfile`, `/profile/edit`):** Allows authenticated users to update their own `Name` and `Email`, and to upload, replace, or remove their profile picture via `EditProfileViewModel` (`enctype="multipart/form-data"` with live client-side preview and anti-forgery `POST` protection). Uploads are validated by extension and binary magic bytes (JPEG, PNG, WebP up to 5 MB) via `IImageStorageService` (`CloudinaryImageStorageService`), previous Cloudinary assets are cleaned up after successful database saves, the target account is always resolved from `ClaimTypes.NameIdentifier` (no `id` parameter is accepted), `UserId`, `Role`, and `CurrentProfileImageUrl` are marked `[BindNever]`, `PasswordHash` is never exposed or editable, duplicate emails and reserved admin emails (for non-admins) are rejected, and the authentication cookie claims are refreshed immediately after saving.

### Configuration

Initial administrator seeding is configuration-driven without hardcoding credentials. Configuration precedence is:

1. **`ADMIN_EMAIL`** environment variable (loaded from a local `.env` file, host environment, or Docker Compose container environment), taking precedence over appsettings;
2. **`Admin:Email`** in `appsettings.json`;
3. Fallback default `admin@alumni.edu.tr` if neither is configured.

`ADMIN_EMAIL` is evaluated **only** during startup database seeding (`DatabaseSeeder`) to ensure the configured institutional admin account has the `Administrator` role without duplicating records. **Login (`AccountController.Login`) never auto-promotes accounts based on email**—user roles are read strictly from the persisted database record and managed solely by `DatabaseSeeder` or an existing `Administrator` through the Admin Panel. Public self-registration (`/Account/Register`) and non-admin profile updates reject the configured `ADMIN_EMAIL` address. Keep real emails, passwords, and secrets out of version control.

## Database and Persistence

Docker Compose defines the `db` (`alumni-postgres`) PostgreSQL service and the `app` (`alumni-app`) application service. The named volume `alumni_postgres_data` stores PostgreSQL data outside the container, so removing and recreating the container with `docker compose down` followed by `docker compose up -d` preserves the data.

> **Important:** Do not use `docker compose down -v` unless you intentionally want to remove the named volume and delete the database data.

### Environment Configuration

The application reads database, mailing, and media settings from environment variables (including loading a local `.env` file in `Program.cs` and re-registering environment variables into `IConfiguration`). Expected variables:

- **PostgreSQL:** `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD`
- **Admin Seeding:** `ADMIN_EMAIL` *(optional; overrides `Admin:Email` in `appsettings.json` for startup seeding in `DatabaseSeeder`; never triggers automatic promotion on login)*
- **Mailtrap SMTP:** `Mailtrap__Host`, `Mailtrap__Port`, `Mailtrap__Username`, `Mailtrap__Password`, `Mailtrap__FromEmail`, `Mailtrap__FromName`
- **Cloudinary Media Storage:** `CLOUDINARY_CLOUD_NAME`, `CLOUDINARY_API_KEY`, `CLOUDINARY_API_SECRET`
- **Application Base URL:** `APP_BASE_URL` *(optional; overrides host when building verification/password-reset email links behind a reverse proxy; enforces `https://` in production)*

The `.env` file contains local configuration and must not be committed (excluded by `.gitignore`). `.env.example` documents the expected variable names with safe placeholder values and can be used as a template. Replace example credentials with your own local values. Never publish real passwords or secrets.

### Apply Migrations

After configuring the environment and starting PostgreSQL, apply the EF Core migrations:

```powershell
dotnet ef database update
```

`Program.cs` also runs `await db.Database.MigrateAsync();` on startup before seeding data. If the EF command is unavailable, check that the project's EF Core tooling is installed and configured before proceeding. Do not delete migrations to resolve a tooling issue.

### Persistence Test

A persistence test was performed by creating a record, stopping and recreating the database container with `docker compose down` and `docker compose up -d`, then checking the record again. The record remained available, confirming that the named volume persisted the data across container recreation.

## Prerequisites

- .NET 9 SDK
- Docker Desktop with Docker Compose
- EF Core command-line tooling for manual migration commands

## Run Locally

1. Clone the repository and enter its directory:

   ```powershell
   git clone https://github.com/miraydestan/alumni.git
   cd alumni
   ```

2. Configure your local environment. Create `.env` from `.env.example` and set local database credentials. Do not commit `.env`.

3. Start PostgreSQL:

   ```powershell
   docker compose up -d db
   docker compose ps
   ```

4. Apply migrations (optional if letting startup `MigrateAsync()` apply them):

   ```powershell
   dotnet ef database update
   ```

5. Run the ASP.NET Core application:

   ```powershell
   dotnet run --launch-profile http
   ```

   Alternatively, build and run the full Docker Compose stack (PostgreSQL on port `5432` and the app container on port `8080`):

   ```powershell
   docker compose up -d --build
   ```

Use the URL printed by `dotnet run` or the configured launch profile. The local `http` launch profile runs at `http://localhost:5067` (and `https` listens on `https://localhost:7160` and `http://localhost:5067`); confirm the actual URL in the terminal or `Properties/launchSettings.json`.

## Main Routes

Assuming the application is running locally at `http://localhost:5067`:

### MVC Routes (Browser)

| Route | Purpose |
|---|---|
| `/` | Home page (`HomeController.Index`) |
| `/about` | About page (`HomeController.About`) |
| `/Home/NotFound` | Custom `"404 – Page Not Found"` page (`HomeController.PageNotFound`) |
| `/Account/Register` (and `/register`) | Self-registration (`Student` / `Alumni`) with verification email dispatch |
| `/Account/VerifyEmail` (and `/verify-email`) | Single-use email verification confirmation endpoint |
| `/Account/ResendVerification` (and `/resend-verification`) | Resend email verification link (non-enumerating) |
| `/Account/ForgotPassword` (and `/forgot-password`) | Request password reset email (non-enumerating) |
| `/Account/ResetPassword` (and `/reset-password`) | Validate single-use reset token and set a new password |
| `/Account/Login` (and `/login`) | Member sign-in (`AccountController.Login`, enforces email verification) |
| `/Account/Logout` (and `/logout`) | Anti-forgery `POST` sign-out (`AccountController.Logout`) |
| `/Account/Profile` (and `/profile`) | Authenticated user's personal profile, avatar & role dashboard (`[Authorize]`) |
| `/Account/EditProfile` (and `/profile/edit`) | Authenticated user's self-profile & Cloudinary avatar editor (`[Authorize]`) |
| `/Account/AccessDenied` (and `/access-denied`) | HTTP `403` access denied page |
| `/Admin`, `/Admin/Users`, `/Admin/MailTest` | Administrator dashboard, User CRUD, and Mail Test SMTP diagnostics (`[Authorize(Roles = "Administrator")]`) |
| `/User` (and `/users`) | Public Alumni directory (write actions require `Administrator`) |
| `/Announcement`, `/Announcement/Details/{id}` | Public announcements list and details |
| `/AnnouncementAdmin` | Announcement administration (`[Authorize(Roles = "Administrator")]`) |
| `/JobPosting` (and `/jobs`) | Public job listings, details, and applicant privacy-filtered view |
| `/JobPosting/MyApplications` | Student's own submitted applications (`[Authorize(Roles = "Student")]`) |
| `/JobPosting/MyJobPostings`, `/JobPosting/ApplicationsReceived` | Alumni's own job postings & received candidates (`[Authorize(Roles = "Alumni")]`) |

### Web API & Utility Routes

| Route | Methods | Purpose |
|---|---|---|
| `/api/users` | `GET`, `POST` | List or create users (`Administrator` only; `POST` requires `CreateUserRequest` with `name`, `email`, `password`, optional `role`) |
| `/api/users/{id}` | `GET`, `PUT`, `PATCH`, `DELETE` | Read/update own account (non-admin password changes require `currentPassword`; refreshes cookie on self-update) or any user as `Administrator`; `DELETE` is `Administrator` only |
| `/api/users/{id}/jobs` | `GET`, `POST` | List or create job postings (`Alumni` for own ID only, or `Administrator` for an `Alumni` target user) |
| `/api/users/{id}/applications` | `GET` | List user's submitted applications (`Student` for own ID only, or `Administrator`) |
| `/api/jobs/{id}/applications` | `GET`, `POST` | `GET`: posting owner (`Alumni`) or `Administrator`; `POST`: `Student` only (`401`/`403` on unauthorized) |
| `/api/jobs/{id}/applications/{applicationId}` | `GET` | Read a specific application (`Administrator`, posting owner `Alumni`, or applicant `Student`) |
| `/api/applications` | `GET`, `POST` | `GET`: role-scoped list (`Admin` all, `Student` own, `Alumni` received); `POST`: `Student` only |
| `/api/applications/{id}` | `GET` | Read a specific application (`Administrator`, posting owner `Alumni`, or applicant `Student`) |
| `/api/health` | `GET`, `POST` | Health check (`{"status":"ok"}`) |
| `/api/swagger` | `GET` | Swagger UI (open `/swagger` to redirect here) |
| `/hello`, `/hello/miray`, `/sum/{number1}/{number2}` | `GET` | Utility endpoints in `AlumniController` |

## Error Handling, 404 Behavior & Testing

### 1. API 404 Responses (`NotFoundGuardianMiddleware`)

Unmatched `/api/*` requests (or requests with `Accept: application/json`) return JSON from `NotFoundGuardianMiddleware`:

```json
{
  "statusCode": 404,
  "title": "Not Found",
  "reason": "The requested resource or endpoint could not be found.",
  "path": "/api/invalid-endpoint"
}
```

Matched `[ApiController]` endpoints returning `NotFound()` (e.g., `GET /api/users/99999` with an authenticated `Administrator` cookie) preserve ASP.NET Core's `ProblemDetails` JSON (`application/problem+json`). Unauthenticated requests to protected `/api/*` endpoints return `401 Unauthorized` JSON, and unauthorized roles return `403 Forbidden` JSON.

**Example Postman tests (`404` / `401` JSON):**
- `GET http://localhost:5067/api/invalid-endpoint` → `404 Not Found` (`NotFoundGuardianMiddleware` JSON)
- `GET http://localhost:5067/api/jobs` → `404 Not Found` (`NotFoundGuardianMiddleware` JSON)
- `GET http://localhost:5067/api/users/99999` (unauthenticated) → `401 Unauthorized` (CookieAuth API JSON)
- `GET http://localhost:5067/api/users/99999` (with `Administrator` `Alumni.Auth` cookie) → `404 Not Found` (`ProblemDetails` JSON)
- `GET http://localhost:5067/nonexistent-page` with header `Accept: application/json` → `404 Not Found` (`NotFoundGuardianMiddleware` JSON)

### 2. Custom MVC 404 Page (`Views/Shared/NotFound.cshtml`)

When a browser navigates to a non-existing non-API URL or an MVC controller returns `NotFound()`, `UseStatusCodePagesWithReExecute("/Home/NotFound")` renders `Views/Shared/NotFound.cshtml` (`404 – Page Not Found` with a **Back to Home** link to `/`) while keeping HTTP status `404`.

**Example Browser tests (`404` HTML):**
- `http://localhost:5067/nonexistent-page`
- `http://localhost:5067/profile/settings`
- `http://localhost:5067/User/Details/99999`
- `http://localhost:5067/Announcement/Details/99999`

### 3. 5xx Guardian Middleware & File Error Logging (`logs/error.logs`)

Unhandled exceptions return a safe JSON `500` payload (`statusCode`, `title`, `reason`, `path`) without leaking exception messages, stack traces, or database credentials, while the full exception is logged to both the Console and `logs/error.logs`.

**Example Authenticated Admin API Request (`POST /api/users` with `CreateUserRequest`):**
- Requires an authenticated `Administrator` `Alumni.Auth` session cookie (`401` unauthenticated, `403` non-admin, `409` duplicate email):
  ```json
  {
    "name": "New Member",
    "email": "new.member@alumni.edu.tr",
    "password": "StrongPassword123!",
    "role": "Alumni"
  }
  ```
- Inspect server-side error logs in PowerShell:
  ```powershell
  Get-Content .\logs\error.logs
  ```

### 4. Request Console Logging & Normal Endpoints

Each request logs one line to the terminal via `RequestLoggingMiddleware` (`time method route restype status duration`), for example:
`10:25:44 GET /api/health health 200 12ms`

**Example normal checks (`200 OK`):**
- Browser: `http://localhost:5067/`, `http://localhost:5067/about`, `http://localhost:5067/User`
- Postman (public): `GET http://localhost:5067/api/health`
- Postman (authenticated `Administrator` cookie): `GET http://localhost:5067/api/users`

## Project Structure

```text
alumni/
├── Controllers/
│   ├── AccountController.cs
│   ├── AdminController.cs
│   ├── AlumniController.cs
│   ├── AnnouncementAdminController.cs
│   ├── AnnouncementController.cs
│   ├── ApiApplicationController.cs
│   ├── ApiJobController.cs
│   ├── ApiUserController.cs
│   ├── HealthController.cs
│   ├── HomeController.cs
│   ├── JobPostingController.cs
│   └── UserController.cs
├── Data/
│   ├── AlumniDbContext.cs
│   ├── Factories/           # Seed data factories (Users with hashed passwords, Announcements, JobPostings)
│   └── Seeders/             # Idempotent database seed & ADMIN_EMAIL promotion logic
├── Logging/
│   └── FileErrorLoggerProvider.cs
├── Middleware/
│   ├── NotFoundGuardianMiddleware.cs
│   ├── RequestLoggingMiddleware.cs
│   └── ServerErrorGuardianMiddleware.cs
├── Migrations/              # EF Core migration files (including tokens & profile images) and model snapshot
├── Models/
│   ├── Admin/               # AdminDashboardViewModel, AdminMailTestViewModel, AdminUserCreate/Edit/DetailsViewModel
│   ├── AccountEmailViewModels.cs # ForgotPassword, ResetPassword, ResendVerification, VerifyEmailResult ViewModels
│   ├── UserToken.cs         # Hashed single-use EmailVerification & PasswordReset token entity
│   └── ...                  # User, Announcement, JobPosting, Application, Auth ViewModels & API DTOs
├── OutServices/
│   ├── Mailing/             # IEmailSender, MailtrapOptions, SmtpEmailSender, AccountEmailTemplates
│   └── Media/               # IImageStorageService, CloudinaryOptions, CloudinaryImageStorageService, ProfileImageValidation
├── Views/
│   ├── Account/             # Register, VerifyEmailResult, ResendVerification, ForgotPassword, ResetPassword, Login, Profile, EditProfile, AccessDenied
│   ├── Admin/               # _AdminLayout, Index, Users, CreateUser, EditUser, UserDetails, DeleteUser, MailTest
│   ├── Announcement/        # Public announcement list and details
│   ├── AnnouncementAdmin/   # Admin-only announcement CRUD
│   ├── Home/                # Index, About
│   ├── JobPosting/          # Index, Details, Applications, MyApplications, MyJobPostings, ApplicationsReceived
│   ├── User/                # Public alumni directory (with avatar display) and Admin-only CRUD views
│   └── Shared/
│       ├── _Layout.cshtml   # Dynamic role-based navigation layout
│       └── NotFound.cshtml  # Generic MVC 404 page
├── tests/
│   └── Alumni.Tests/        # xUnit automated test suite (Account, Admin, Mailing, Media)
├── wwwroot/                 # Static assets (css/site.css, images/)
├── logs/                    # Runtime-created directory containing error.logs (excluded by .gitignore)
├── Alumni.csproj            # .NET project and package references (EF Core, Npgsql, MailKit, CloudinaryDotNet, Swagger)
├── Alumni.http              # Sample HTTP requests
├── Program.cs               # DI, Cookie Auth, PasswordHasher, logging, middleware pipeline, and routing
├── docker-compose.yml       # PostgreSQL and app services
├── Dockerfile               # Multi-stage container build for application service
├── .env.example             # Example environment variable names and values
├── ddd.md                   # Data Design Documentation
└── README.md
```

## Implemented and Planned Scope

**Implemented (current project):** ASP.NET Core MVC and Web API, `User`, `UserToken`, `Announcement`, `JobPosting`, and `Application` entities, PostgreSQL persistence, EF Core migrations (`InitialCreate`, `AddJobPostings`, `AddApplications`, `AddBilingualAnnouncementFields`, `AddUserAuthenticationAndRoles`, `AddEmailVerificationAndPasswordResetTokens`, `AddUserProfileImageFields`) and idempotent seeding, Cookie Authentication (`Alumni.Auth`) with `IPasswordHasher<User>` (PBKDF2-SHA256), registration email verification and self-service forgot/reset password via MailKit/Mailtrap (`IEmailSender`, `SmtpEmailSender`, `MailtrapOptions`), Cloudinary profile picture upload/replacement/deletion (`IImageStorageService`, `CloudinaryImageStorageService`, `CloudinaryOptions`), role-based authorization (`Administrator`, `Alumni`, `Student`) across MVC and REST API controllers, Admin Panel (`/Admin`, `/Admin/MailTest`), dynamic role-based navigation, user-specific pages (`/Account/Profile`, `/Account/EditProfile`, `/JobPosting/MyApplications`, `/JobPosting/MyJobPostings`, `/JobPosting/ApplicationsReceived`), `RequestLoggingMiddleware`, `ServerErrorGuardianMiddleware`, `NotFoundGuardianMiddleware`, generic MVC 404 page (`Views/Shared/NotFound.cshtml`), file-based error logging (`logs/error.logs`), Docker Compose (`db` and `app`), and Swagger UI.

**Planned / not yet implemented:** extended alumni academic profiles (departments, graduation details, job experience), job posting edit/delete UI, JWT Bearer authentication for external stateless API clients, and external university Single Sign-On (SSO). These should be marked implemented only after their models, routes, and persistence are present in the codebase.

## Brand & Design Guidelines

- [Brand Guidelines](brand.md): Official brand identity, institutional naming conventions (ALUMNI), bilingual descriptions, and approved visual direction.
- [Design System](DESIGN.md): Authoritative single source of truth for UI components, color palette tokens, typography rules, 8pt spacing grid, and accessibility standards.

## Documentation

- [Brand Guidelines](brand.md)
- [Design System](DESIGN.md)
- [Data Design Documentation (DDD)](ddd.md): See [ddd.md](ddd.md) for the current data model, database design, `JobPosting` business rules, persistence configuration, and planned domain entities.

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.
