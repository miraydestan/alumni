using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Alumni.Data;
using Alumni.Models;
using Alumni.Models.Admin;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;

namespace Alumni.Controllers;

[Authorize(Roles = "Administrator")]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("Admin")]
public class AdminController : Controller
{
    private const string TestEmailSubject = "Alumni System – Mailtrap Test Email";

    private static readonly EmailAddressAttribute EmailValidator = new();

    private readonly AlumniDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IEmailSender _emailSender;
    private readonly IImageStorageService _imageStorageService;
    private readonly ILogger<AdminController> _logger;

    private static readonly HashSet<string> ValidRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Administrator",
        "Alumni",
        "Student"
    };

    public AdminController(
        AlumniDbContext db,
        IPasswordHasher<User> passwordHasher,
        IEmailSender emailSender,
        IImageStorageService imageStorageService,
        ILogger<AdminController> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _emailSender = emailSender;
        _imageStorageService = imageStorageService;
        _logger = logger;
    }

    // ── DASHBOARD ────────────────────────────────────────────────────────────
    // GET: /Admin or /Admin/Index
    [HttpGet("")]
    [HttpGet("Index")]
    public async Task<IActionResult> Index()
    {
        ViewData["ActiveAdminTab"] = "Dashboard";
        ViewData["ActivePage"] = "AdminDashboard";

        var totalUsers = await _db.Users.CountAsync();
        var totalAlumni = await _db.Users.CountAsync(u => u.Role == "Alumni");
        var totalStudents = await _db.Users.CountAsync(u => u.Role == "Student");
        var totalAdmins = await _db.Users.CountAsync(u => u.Role == "Administrator");
        var totalAnnouncements = await _db.Announcements.CountAsync();
        var totalJobPostings = await _db.JobPostings.CountAsync();
        var totalApplications = await _db.Applications.CountAsync();

        var recentUsers = await _db.Users
            .OrderByDescending(u => u.Id)
            .Take(5)
            .ToListAsync();

        var vm = new AdminDashboardViewModel
        {
            TotalUsers = totalUsers,
            TotalAlumni = totalAlumni,
            TotalStudents = totalStudents,
            TotalAdministrators = totalAdmins,
            TotalAnnouncements = totalAnnouncements,
            TotalJobPostings = totalJobPostings,
            TotalApplications = totalApplications,
            RecentUsers = recentUsers
        };

        return View(vm);
    }

    // ── USER MANAGEMENT (READ ALL) ───────────────────────────────────────────
    // GET: /Admin/Users
    [HttpGet("Users")]
    public async Task<IActionResult> Users(string? q, string? role)
    {
        ViewData["ActiveAdminTab"] = "Users";
        ViewData["ActivePage"] = "AdminUsers";
        ViewData["SearchQuery"] = q;
        ViewData["SelectedRole"] = role;

        var query = _db.Users.AsQueryable();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim().ToLower();
            query = query.Where(u => u.Name.ToLower().Contains(search) || u.Email.ToLower().Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(role) && ValidRoles.Contains(role))
        {
            query = query.Where(u => u.Role == role);
        }

        var users = await query
            .OrderByDescending(u => u.Id)
            .ToListAsync();

        return View(users);
    }

    // ── CREATE USER ──────────────────────────────────────────────────────────
    // GET: /Admin/Users/Create
    [HttpGet("Users/Create")]
    public IActionResult CreateUser()
    {
        ViewData["ActiveAdminTab"] = "CreateUser";
        return View(new AdminUserCreateViewModel());
    }

    // POST: /Admin/Users/Create
    [HttpPost("Users/Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateUser(AdminUserCreateViewModel model)
    {
        ViewData["ActiveAdminTab"] = "CreateUser";

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (!ValidRoles.Contains(model.Role))
        {
            ModelState.AddModelError(nameof(model.Role), "Please select a valid role: Administrator, Alumni, or Student.");
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToLowerInvariant();
        var emailExists = await _db.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail);
        if (emailExists)
        {
            ModelState.AddModelError(nameof(model.Email), "A user with this email address is already registered.");
            return View(model);
        }

        var canonicalRole = model.Role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ? "Administrator"
            : model.Role.Equals("Student", StringComparison.OrdinalIgnoreCase) ? "Student"
            : "Alumni";

        var newUser = new User
        {
            Name = model.Name.Trim(),
            Email = model.Email.Trim(),
            Role = canonicalRole
        };

        newUser.PasswordHash = _passwordHasher.HashPassword(newUser, model.Password);

        _db.Users.Add(newUser);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError(nameof(model.Email), "A user with this email address is already registered.");
            return View(model);
        }

        TempData["SuccessMessage"] = $"User '{newUser.Name}' ({newUser.Email}) was successfully created as {newUser.Role}.";
        return RedirectToAction(nameof(Users));
    }

    // ── USER DETAILS ─────────────────────────────────────────────────────────
    // GET: /Admin/Users/Details/{id}
    [HttpGet("Users/Details/{id:int}")]
    public async Task<IActionResult> UserDetails(int id)
    {
        ViewData["ActiveAdminTab"] = "Users";

        var user = await _db.Users
            .Include(u => u.JobPostings)
            .Include(u => u.Applications)
                .ThenInclude(a => a.JobPosting)
            .FirstOrDefaultAsync(u => u.Id == id);

        if (user == null)
        {
            TempData["ErrorMessage"] = $"User with ID {id} was not found.";
            return RedirectToAction(nameof(Users));
        }

        var vm = new AdminUserDetailsViewModel
        {
            User = user,
            JobPostings = user.JobPostings.ToList(),
            Applications = user.Applications.ToList(),
            IsCurrentAdmin = IsCurrentUser(user)
        };

        return View(vm);
    }

    // ── EDIT USER ────────────────────────────────────────────────────────────
    // GET: /Admin/Users/Edit/{id}
    [HttpGet("Users/Edit/{id:int}")]
    public async Task<IActionResult> EditUser(int id)
    {
        ViewData["ActiveAdminTab"] = "Users";

        var user = await _db.Users.FindAsync(id);
        if (user == null)
        {
            TempData["ErrorMessage"] = $"User with ID {id} was not found.";
            return RedirectToAction(nameof(Users));
        }

        var vm = new AdminUserEditViewModel
        {
            Id = user.Id,
            Name = user.Name,
            Email = user.Email,
            Role = user.Role,
            IsCurrentAdmin = IsCurrentUser(user)
        };

        return View(vm);
    }

    // POST: /Admin/Users/Edit/{id}
    [HttpPost("Users/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditUser(int id, AdminUserEditViewModel model)
    {
        ViewData["ActiveAdminTab"] = "Users";

        if (id != model.Id)
        {
            return BadRequest();
        }

        var user = await _db.Users.FindAsync(id);
        if (user == null)
        {
            TempData["ErrorMessage"] = $"User with ID {id} was not found.";
            return RedirectToAction(nameof(Users));
        }

        model.IsCurrentAdmin = IsCurrentUser(user);

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        if (!ValidRoles.Contains(model.Role))
        {
            ModelState.AddModelError(nameof(model.Role), "Please select a valid role: Administrator, Alumni, or Student.");
            return View(model);
        }

        // Security Guard: Prevent an administrator from revoking their own administrator privileges
        if (model.IsCurrentAdmin && !string.Equals(model.Role, "Administrator", StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.Role), "Security Guard: You cannot demote your own account or revoke your own Administrator privileges.");
            return View(model);
        }

        // Duplicate email check across other users
        var normalizedEmail = model.Email.Trim().ToLowerInvariant();
        var emailExists = await _db.Users.AnyAsync(u => u.Id != id && u.Email.ToLower() == normalizedEmail);
        if (emailExists)
        {
            ModelState.AddModelError(nameof(model.Email), "Another user with this email address already exists.");
            return View(model);
        }

        var canonicalRole = model.Role.Equals("Administrator", StringComparison.OrdinalIgnoreCase) ? "Administrator"
            : model.Role.Equals("Student", StringComparison.OrdinalIgnoreCase) ? "Student"
            : "Alumni";

        user.Name = model.Name.Trim();
        user.Email = model.Email.Trim();
        user.Role = canonicalRole;

        // Update password if a new one was provided
        if (!string.IsNullOrWhiteSpace(model.NewPassword))
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, model.NewPassword);
        }

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError(nameof(model.Email), "Another user with this email address already exists.");
            return View(model);
        }

        // Refresh authentication cookie claims if the administrator updated their own profile
        if (model.IsCurrentAdmin)
        {
            var authResult = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var isPersistent = authResult.Properties?.IsPersistent ?? false;
            var expiresUtc = authResult.Properties?.ExpiresUtc;

            var updatedClaims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Name),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Role, user.Role)
            };

            var updatedIdentity = new ClaimsIdentity(updatedClaims, CookieAuthenticationDefaults.AuthenticationScheme);
            var updatedPrincipal = new ClaimsPrincipal(updatedIdentity);
            var authProperties = new AuthenticationProperties
            {
                IsPersistent = isPersistent,
                ExpiresUtc = isPersistent ? (expiresUtc ?? DateTimeOffset.UtcNow.AddDays(7)) : null
            };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                updatedPrincipal,
                authProperties);
        }

        TempData["SuccessMessage"] = $"User '{user.Name}' was successfully updated.";
        return RedirectToAction(nameof(Users));
    }

    // ── DELETE USER ──────────────────────────────────────────────────────────
    // GET: /Admin/Users/Delete/{id}
    [HttpGet("Users/Delete/{id:int}")]
    public async Task<IActionResult> DeleteUser(int id)
    {
        ViewData["ActiveAdminTab"] = "Users";

        var user = await _db.Users
            .Include(u => u.JobPostings)
            .Include(u => u.Applications)
            .FirstOrDefaultAsync(u => u.Id == id);

        if (user == null)
        {
            TempData["ErrorMessage"] = $"User with ID {id} was not found.";
            return RedirectToAction(nameof(Users));
        }

        var vm = new AdminUserDetailsViewModel
        {
            User = user,
            JobPostings = user.JobPostings.ToList(),
            Applications = user.Applications.ToList(),
            IsCurrentAdmin = IsCurrentUser(user)
        };

        return View(vm);
    }

    // POST: /Admin/Users/Delete/{id}
    [HttpPost("Users/Delete/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteUserConfirmed(int id, CancellationToken cancellationToken = default)
    {
        ViewData["ActiveAdminTab"] = "Users";

        var user = await _db.Users
            .Include(u => u.JobPostings)
            .Include(u => u.Applications)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        if (user == null)
        {
            TempData["ErrorMessage"] = $"User with ID {id} was not found.";
            return RedirectToAction(nameof(Users));
        }

        // Security Guard 1: Prevent an administrator from deleting their own account
        if (IsCurrentUser(user))
        {
            TempData["ErrorMessage"] = "Security Guard: You cannot delete your own Administrator account.";
            return RedirectToAction(nameof(Users));
        }

        // Security Guard 2: Prevent deleting users with dependent records (ON DELETE RESTRICT in database)
        if (user.JobPostings.Count > 0 || user.Applications.Count > 0)
        {
            TempData["ErrorMessage"] = $"Cannot delete user '{user.Name}': account has active dependencies ({user.JobPostings.Count} job postings, {user.Applications.Count} applications). Reassign or remove these records first.";
            return RedirectToAction(nameof(Users));
        }

        var profileImagePublicId = user.ProfileImagePublicId;
        var deletedUserId = user.Id;

        _db.Users.Remove(user);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            TempData["SuccessMessage"] = $"User '{user.Name}' ({user.Email}) was successfully removed.";
        }
        catch (DbUpdateException)
        {
            TempData["ErrorMessage"] = $"Cannot delete user '{user.Name}' because related records still reference this account.";
            return RedirectToAction(nameof(Users));
        }

        // Best-effort cleanup of the deleted user's Cloudinary profile image after successful DB deletion
        if (!string.IsNullOrWhiteSpace(profileImagePublicId))
        {
            var isShared = await _db.Users.AnyAsync(
                u => u.ProfileImagePublicId == profileImagePublicId,
                cancellationToken);

            if (!isShared)
            {
                try
                {
                    await _imageStorageService.DeleteImageAsync(profileImagePublicId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "Failed to clean up Cloudinary profile image for deleted user {UserId} ({ErrorType}).",
                        deletedUserId,
                        ex.GetType().Name);
                }
            }
        }

        return RedirectToAction(nameof(Users));
    }

    // ── MAIL TEST (SMTP DIAGNOSTICS) ─────────────────────────────────────────
    // GET: /Admin/MailTest
    [HttpGet("MailTest")]
    public async Task<IActionResult> MailTest()
    {
        ViewData["ActiveAdminTab"] = "MailTest";
        ViewData["ActivePage"] = "AdminMailTest";

        var recipientEmail = await ResolveAuthenticatedAdminEmailAsync();
        var vm = new AdminMailTestViewModel
        {
            AdministratorName = User.Identity?.Name ?? "Administrator",
            RecipientEmail = recipientEmail ?? string.Empty,
            HasValidRecipientEmail = !string.IsNullOrEmpty(recipientEmail)
        };

        return View(vm);
    }

    // POST: /Admin/MailTest
    [HttpPost("MailTest")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendTestEmail(CancellationToken cancellationToken)
    {
        ViewData["ActiveAdminTab"] = "MailTest";
        ViewData["ActivePage"] = "AdminMailTest";

        var recipientEmail = await ResolveAuthenticatedAdminEmailAsync();
        if (string.IsNullOrEmpty(recipientEmail))
        {
            _logger.LogWarning("Admin mail test aborted because the authenticated administrator has no valid email address.");
            TempData["ErrorMessage"] = "Unable to send the test email. Your administrator account does not have a valid email address.";
            return RedirectToAction(nameof(MailTest));
        }

        var adminName = string.IsNullOrWhiteSpace(User.Identity?.Name)
            ? "Administrator"
            : User.Identity.Name.Trim();
        var initiatedAtUtc = DateTimeOffset.UtcNow;
        var htmlBody = BuildTestEmailHtml(adminName, initiatedAtUtc);

        try
        {
            await _emailSender.SendEmailAsync(recipientEmail, TestEmailSubject, htmlBody, cancellationToken);
            _logger.LogInformation("Administrator mail test completed successfully.");
            TempData["SuccessMessage"] = "Test email sent successfully. Please check your Mailtrap Inbox.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Administrator mail test failed ({ErrorType}). Verify Mailtrap SMTP configuration and connectivity.",
                ex.GetType().Name);
            TempData["ErrorMessage"] = "Unable to send the test email. Please check the mailing configuration.";
        }

        return RedirectToAction(nameof(MailTest));
    }

    // ── SECURITY HELPER ──────────────────────────────────────────────────────
    private async Task<string?> ResolveAuthenticatedAdminEmailAsync()
    {
        var claimEmail = User.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (IsValidEmail(claimEmail))
        {
            return claimEmail;
        }

        var currentUserIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (int.TryParse(currentUserIdStr, out var currentUserId))
        {
            var adminUser = await _db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == currentUserId && u.Role == "Administrator");
            var dbEmail = adminUser?.Email?.Trim();
            if (IsValidEmail(dbEmail))
            {
                return dbEmail;
            }
        }

        return null;
    }

    private static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        return EmailValidator.IsValid(email);
    }

    private static string BuildTestEmailHtml(string administratorName, DateTimeOffset initiatedAtUtc)
    {
        var safeAdminName = WebUtility.HtmlEncode(administratorName);
        var timestamp = initiatedAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <title>Alumni Tracking System - Test Email</title>
            </head>
            <body style="margin:0;padding:24px;background-color:#F8FAFC;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;color:#1E293B;">
                <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:600px;margin:0 auto;background-color:#FFFFFF;border:1px solid #E2E8F0;border-radius:8px;overflow:hidden;">
                    <tr>
                        <td style="background-color:#111C33;padding:20px 24px;border-bottom:3px solid #DDA83B;">
                            <h1 style="margin:0;font-size:20px;color:#FFFFFF;font-weight:700;letter-spacing:0.02em;">Alumni Tracking System</h1>
                            <p style="margin:4px 0 0;font-size:12px;color:#CBD5E1;text-transform:uppercase;letter-spacing:0.08em;">Mailtrap SMTP Diagnostic Test</p>
                        </td>
                    </tr>
                    <tr>
                        <td style="padding:24px;">
                            <p style="margin:0 0 12px;font-size:15px;line-height:1.6;">Hello {{safeAdminName}},</p>
                            <p style="margin:0 0 16px;font-size:15px;line-height:1.6;">
                                This test email confirms that outbound SMTP email delivery from the <strong>Alumni Tracking System</strong> Admin Panel is configured and working properly.
                            </p>
                            <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background-color:#F8FAFC;border:1px solid #E2E8F0;border-radius:6px;margin-bottom:16px;">
                                <tr>
                                    <td style="padding:12px 16px;font-size:13px;color:#475569;">
                                        <strong>Initiated at:</strong> {{timestamp}}
                                    </td>
                                </tr>
                            </table>
                            <p style="margin:0;font-size:13px;color:#64748B;line-height:1.5;">
                                This message was triggered manually by an authenticated administrator via the Admin Governance Portal.
                            </p>
                        </td>
                    </tr>
                </table>
            </body>
            </html>
            """;
    }

    private bool IsCurrentUser(User user)
    {
        var currentUserIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (int.TryParse(currentUserIdStr, out var currentUserId) && currentUserId == user.Id)
        {
            return true;
        }

        var currentUserEmail = User.FindFirstValue(ClaimTypes.Email);
        return !string.IsNullOrEmpty(currentUserEmail) &&
               string.Equals(currentUserEmail, user.Email, StringComparison.OrdinalIgnoreCase);
    }
}
