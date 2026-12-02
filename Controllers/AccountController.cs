using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Alumni.Data;
using Alumni.Models;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;

namespace Alumni.Controllers;

[ApiExplorerSettings(IgnoreApi = true)]
public class AccountController : Controller
{
    internal static readonly TimeSpan EmailVerificationTokenLifetime = TimeSpan.FromHours(24);
    internal static readonly TimeSpan PasswordResetTokenLifetime = TimeSpan.FromMinutes(30);

    private readonly AlumniDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IConfiguration _configuration;
    private readonly IEmailSender _emailSender;
    private readonly IImageStorageService _imageStorageService;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<AccountController> _logger;

    // Allowed self-registration roles. "Administrator" is strictly prohibited.
    private static readonly HashSet<string> AllowedUserTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Alumni",
        "Student"
    };

    public AccountController(
        AlumniDbContext db,
        IPasswordHasher<User> passwordHasher,
        IConfiguration configuration,
        IEmailSender emailSender,
        IImageStorageService imageStorageService,
        IWebHostEnvironment environment,
        ILogger<AccountController> logger)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _configuration = configuration;
        _emailSender = emailSender;
        _imageStorageService = imageStorageService;
        _environment = environment;
        _logger = logger;
    }

    // GET: /Account/Register or /register
    [HttpGet]
    [Route("Account/Register")]
    [Route("register")]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        ViewData["Title"] = "Member Registration";
        ViewData["ActivePage"] = "Register";
        return View(new RegisterViewModel());
    }

    // POST: /Account/Register or /register
    [HttpPost]
    [Route("Account/Register")]
    [Route("register")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model, CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Member Registration";
        ViewData["ActivePage"] = "Register";

        // 1. Model State Validation (HTML5 / DataAnnotations)
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        // 2. Strict Role & Security Check
        // Explicitly reject any attempt to register as Administrator
        if (string.Equals(model.UserType, "Administrator", StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.UserType), "Registration as Administrator is strictly prohibited.");
            return View(model);
        }

        if (!AllowedUserTypes.Contains(model.UserType))
        {
            ModelState.AddModelError(nameof(model.UserType), "Invalid user type. Permitted roles are Alumni or Student.");
            return View(model);
        }

        var canonicalRole = string.Equals(model.UserType, "Student", StringComparison.OrdinalIgnoreCase)
            ? "Student"
            : "Alumni";

        // 3. Password Confirmation Check
        if (model.Password != model.ConfirmPassword)
        {
            ModelState.AddModelError(nameof(model.ConfirmPassword), "The password and confirmation password do not match.");
            return View(model);
        }

        // 4. Block Self-Registration with Reserved Configured Admin Email
        var trimmedEmail = model.Email.Trim();
        var configuredAdminEmail = GetConfiguredAdminEmail();
        if (!string.IsNullOrWhiteSpace(configuredAdminEmail) &&
            string.Equals(trimmedEmail, configuredAdminEmail, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.Email), "This email address is reserved for system administration.");
            return View(model);
        }

        // 5. Duplicate Email Prevention (Case-insensitive)
        var normalizedEmail = trimmedEmail.ToLowerInvariant();
        var emailExists = await _db.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);
        if (emailExists)
        {
            ModelState.AddModelError(nameof(model.Email), "An account with this email address is already registered.");
            return View(model);
        }

        // 6. Construct User Entity with Secure Password Hash (unverified until email link is confirmed)
        var newUser = new User
        {
            Name = model.Name.Trim(),
            Email = trimmedEmail,
            Role = canonicalRole,
            IsEmailVerified = false
        };

        // Secure password hashing with PBKDF2-SHA256 and cryptographic salt
        newUser.PasswordHash = _passwordHasher.HashPassword(newUser, model.Password);

        // 7. Persist User to PostgreSQL Database
        _db.Users.Add(newUser);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError(nameof(model.Email), "An account with this email address is already registered.");
            return View(model);
        }

        // 8. Issue single-use email verification token and dispatch verification email
        try
        {
            var rawToken = await IssueTokenAsync(
                newUser.Id,
                UserTokenPurposes.EmailVerification,
                EmailVerificationTokenLifetime,
                cancellationToken);
            var verificationUrl = BuildAccountActionUrl(nameof(VerifyEmail), new { token = rawToken });
            var htmlBody = AccountEmailTemplates.BuildEmailVerificationHtml(
                newUser.Name,
                verificationUrl,
                EmailVerificationTokenLifetime);

            await _emailSender.SendEmailAsync(
                newUser.Email,
                AccountEmailTemplates.EmailVerificationSubject,
                htmlBody,
                cancellationToken);

            TempData["SuccessMessage"] = "Registration successful! We sent a verification link to your email address. Please verify your email before signing in.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Verification email dispatch failed after registration ({ErrorType}).",
                ex.GetType().Name);
            TempData["ErrorMessage"] = "Your account was created, but we could not send the verification email right now. Please use 'Resend Verification Email' to try again.";
        }

        return RedirectToAction(nameof(Login));
    }

    // GET: /Account/Login or /login
    [HttpGet]
    [Route("Account/Login")]
    [Route("login")]
    public IActionResult Login(string? returnUrl = null)
    {
        // If already logged in, redirect to returnUrl or homepage
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToLocal(returnUrl);
        }

        ViewData["Title"] = "Member Login";
        ViewData["ActivePage"] = "Login";
        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    // POST: /Account/Login or /login
    [HttpPost]
    [Route("Account/Login")]
    [Route("login")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        ViewData["Title"] = "Member Login";
        ViewData["ActivePage"] = "Login";

        // 1. Validate Form Inputs
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToLowerInvariant();

        // 2. Retrieve User from PostgreSQL using EF Core (Case-Insensitive)
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail);

        // Security: Generic error message for both nonexistent email and wrong password
        // Prevents user enumeration attacks
        if (user == null || string.IsNullOrEmpty(user.PasswordHash))
        {
            ModelState.AddModelError(string.Empty, "Invalid email address or password.");
            return View(model);
        }

        // 3. Cryptographic Password Verification
        var verificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, model.Password);
        if (verificationResult == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(string.Empty, "Invalid email address or password.");
            return View(model);
        }

        // 3b. Enforce email verification only after password matches (prevents account enumeration)
        if (!user.IsEmailVerified)
        {
            ViewData["ShowResendVerification"] = true;
            ModelState.AddModelError(
                string.Empty,
                "Please verify your email address before signing in. You can request a new verification link below.");
            return View(model);
        }

        // 4. Construct Claims Principal strictly from the persisted database Role
        // (No automatic role promotion by email during login; roles are managed only via DatabaseSeeder or Admin Panel)
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role)
        };

        var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var claimsPrincipal = new ClaimsPrincipal(claimsIdentity);

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = model.RememberMe,
            ExpiresUtc = model.RememberMe
                ? DateTimeOffset.UtcNow.AddDays(7)
                : null
        };

        // 5. Issue Fresh Cookie Authentication Session (Mitigates session fixation)
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            claimsPrincipal,
            authProperties);

        TempData["SuccessMessage"] = $"Welcome back, {user.Name}!";

        // 6. Safe Local Redirection (Prevents Open Redirect Vulnerabilities)
        return RedirectToLocal(model.ReturnUrl);
    }

    // POST: /Account/Logout or /logout
    [HttpPost]
    [Route("Account/Logout")]
    [Route("logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["SuccessMessage"] = "You have been successfully signed out.";
        return RedirectToAction("Index", "Home");
    }

    // GET: /Account/Logout or /logout (Safety redirect for direct URL hits)
    [HttpGet]
    [Route("Account/Logout")]
    [Route("logout")]
    public IActionResult LogoutGet()
    {
        return RedirectToAction("Index", "Home");
    }

    // GET: /Account/Profile or /profile
    [Authorize]
    [HttpGet]
    [Route("Account/Profile")]
    [Route("profile")]
    public async Task<IActionResult> Profile()
    {
        ViewData["Title"] = "My Profile";
        ViewData["ActivePage"] = "Profile";

        var userId = GetCurrentUserId();
        if (userId <= 0)
        {
            return RedirectToAction(nameof(Login));
        }

        var user = await _db.Users
            .Include(u => u.JobPostings)
                .ThenInclude(j => j.Applications)
                    .ThenInclude(a => a.User)
            .Include(u => u.Applications)
                .ThenInclude(a => a.JobPosting)
                    .ThenInclude(j => j!.User)
            .FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        return View(user);
    }

    // GET: /Account/EditProfile or /profile/edit
    [Authorize]
    [HttpGet]
    [Route("Account/EditProfile")]
    [Route("profile/edit")]
    public async Task<IActionResult> EditProfile()
    {
        ViewData["Title"] = "Edit Profile";
        ViewData["ActivePage"] = "Profile";

        var userId = GetCurrentUserId();
        if (userId <= 0)
        {
            return RedirectToAction(nameof(Login));
        }

        var user = await _db.Users.FindAsync(userId);
        if (user == null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        var vm = new EditProfileViewModel
        {
            UserId = user.Id,
            Role = user.Role,
            Name = user.Name,
            Email = user.Email,
            CurrentProfileImageUrl = user.ProfileImageUrl
        };

        return View(vm);
    }

    // POST: /Account/EditProfile or /profile/edit
    [Authorize]
    [HttpPost]
    [Route("Account/EditProfile")]
    [Route("profile/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditProfile(
        EditProfileViewModel model,
        CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Edit Profile";
        ViewData["ActivePage"] = "Profile";

        // Security: Always identify target account exclusively from authenticated claims
        var userId = GetCurrentUserId();
        if (userId <= 0)
        {
            return RedirectToAction(nameof(Login));
        }

        var user = await _db.Users.FindAsync(new object[] { userId }, cancellationToken);
        if (user == null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        // Re-populate read-only display fields from authoritative database record
        model.UserId = user.Id;
        model.Role = user.Role;
        model.CurrentProfileImageUrl = user.ProfileImageUrl;

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var trimmedName = model.Name.Trim();
        var trimmedEmail = model.Email.Trim();
        var normalizedEmail = trimmedEmail.ToLowerInvariant();

        // Security: Prevent non-administrators from changing their email to the reserved configured Admin email
        var configuredAdminEmail = GetConfiguredAdminEmail();
        if (!string.Equals(user.Role, "Administrator", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(configuredAdminEmail) &&
            string.Equals(trimmedEmail, configuredAdminEmail, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(model.Email), "This email address is reserved for system administration.");
            return View(model);
        }

        // Check duplicate email against all OTHER users (case-insensitive)
        var emailInUse = await _db.Users.AnyAsync(
            u => u.Id != userId && u.Email.ToLower() == normalizedEmail,
            cancellationToken);
        if (emailInUse)
        {
            ModelState.AddModelError(nameof(model.Email), "This email address is already registered to another account.");
            return View(model);
        }

        // Handle optional profile picture upload or removal via Cloudinary
        string? previousPublicId = null;
        string? newlyUploadedPublicId = null;

        if (model.ProfilePicture is { Length: > 0 })
        {
            try
            {
                var uploadResult = await _imageStorageService.UploadProfileImageAsync(
                    model.ProfilePicture,
                    user.Id,
                    cancellationToken);

                previousPublicId = user.ProfileImagePublicId;
                newlyUploadedPublicId = uploadResult.PublicId;
                user.ProfileImageUrl = uploadResult.SecureUrl;
                user.ProfileImagePublicId = uploadResult.PublicId;
            }
            catch (ArgumentException ex)
            {
                ModelState.AddModelError(nameof(model.ProfilePicture), ex.Message);
                return View(model);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Profile picture upload failed for user {UserId} ({ErrorType}).",
                    user.Id,
                    ex.GetType().Name);
                ModelState.AddModelError(
                    nameof(model.ProfilePicture),
                    "Unable to upload your profile picture right now. Please try again later.");
                return View(model);
            }
        }
        else if (model.RemoveProfilePicture && !string.IsNullOrWhiteSpace(user.ProfileImagePublicId))
        {
            previousPublicId = user.ProfileImagePublicId;
            user.ProfileImageUrl = null;
            user.ProfileImagePublicId = null;
        }

        // Update only permitted profile fields; Role and PasswordHash are strictly untouched
        user.Name = trimmedName;
        user.Email = trimmedEmail;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Roll back any newly uploaded Cloudinary asset if DB persistence failed
            if (!string.IsNullOrWhiteSpace(newlyUploadedPublicId))
            {
                try
                {
                    await _imageStorageService.DeleteImageAsync(newlyUploadedPublicId, CancellationToken.None);
                }
                catch (Exception cleanupEx)
                {
                    _logger.LogWarning(
                        "Failed to roll back uploaded profile image for user {UserId} ({ErrorType}).",
                        user.Id,
                        cleanupEx.GetType().Name);
                }
            }

            ModelState.AddModelError(nameof(model.Email), "This email address is already registered to another account.");
            return View(model);
        }

        // Safely delete the previous Cloudinary asset only after the database update succeeded
        if (!string.IsNullOrWhiteSpace(previousPublicId)
            && !string.Equals(previousPublicId, user.ProfileImagePublicId, StringComparison.Ordinal))
        {
            try
            {
                await _imageStorageService.DeleteImageAsync(previousPublicId, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Previous profile image cleanup failed for user {UserId} ({ErrorType}).",
                    user.Id,
                    ex.GetType().Name);
            }
        }

        // Refresh authentication cookie claims so navbar and session reflect updated Name & Email immediately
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

        TempData["SuccessMessage"] = "Your profile information has been updated successfully.";
        return RedirectToAction(nameof(Profile));
    }

    private int GetCurrentUserId()
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(userIdClaim, out var userId) ? userId : 0;
    }

    private string GetConfiguredAdminEmail()
    {
        var envAdminEmail = Environment.GetEnvironmentVariable("ADMIN_EMAIL");
        var configAdminEmail = _configuration["Admin:Email"];
        return !string.IsNullOrWhiteSpace(envAdminEmail)
            ? envAdminEmail.Trim()
            : !string.IsNullOrWhiteSpace(configAdminEmail)
                ? configAdminEmail.Trim()
                : "admin@alumni.edu.tr";
    }

    // ── EMAIL VERIFICATION ───────────────────────────────────────────────────
    // GET: /Account/VerifyEmail or /verify-email
    [HttpGet]
    [Route("Account/VerifyEmail")]
    [Route("verify-email")]
    public async Task<IActionResult> VerifyEmail([FromQuery] string? token, CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Email Verification";
        ViewData["ActivePage"] = "Login";

        if (string.IsNullOrWhiteSpace(token))
        {
            return View("VerifyEmailResult", new VerifyEmailResultViewModel
            {
                Succeeded = false,
                IsExpired = false,
                Title = "Invalid Verification Link",
                Message = "This verification link is invalid or incomplete. Please request a new verification email."
            });
        }

        var tokenHash = UserToken.ComputeTokenHash(token.Trim());
        var utcNow = DateTime.UtcNow;

        var userToken = await _db.UserTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(
                t => t.TokenHash == tokenHash && t.Purpose == UserTokenPurposes.EmailVerification,
                cancellationToken);

        if (userToken is null || userToken.User is null || userToken.UsedAtUtc is not null)
        {
            return View("VerifyEmailResult", new VerifyEmailResultViewModel
            {
                Succeeded = false,
                IsExpired = false,
                Title = "Invalid or Used Verification Link",
                Message = "This verification link is invalid or has already been used. If you still need to verify your account, request a new link below."
            });
        }

        if (userToken.ExpiresAtUtc <= utcNow)
        {
            return View("VerifyEmailResult", new VerifyEmailResultViewModel
            {
                Succeeded = false,
                IsExpired = true,
                Title = "Verification Link Expired",
                Message = "This verification link has expired. Please request a new verification email to activate your account."
            });
        }

        userToken.UsedAtUtc = utcNow;
        userToken.User.IsEmailVerified = true;

        var otherUnusedTokens = await _db.UserTokens
            .Where(t => t.UserId == userToken.UserId
                && t.Purpose == UserTokenPurposes.EmailVerification
                && t.UsedAtUtc == null
                && t.Id != userToken.Id)
            .ToListAsync(cancellationToken);

        foreach (var staleToken in otherUnusedTokens)
        {
            staleToken.UsedAtUtc = utcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);

        return View("VerifyEmailResult", new VerifyEmailResultViewModel
        {
            Succeeded = true,
            IsExpired = false,
            Title = "Email Address Verified",
            Message = "Your email address has been verified successfully. You may now sign in to the Alumni Tracking System."
        });
    }

    // GET: /Account/ResendVerification or /resend-verification
    [HttpGet]
    [Route("Account/ResendVerification")]
    [Route("resend-verification")]
    public IActionResult ResendVerification()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        ViewData["Title"] = "Resend Verification Email";
        ViewData["ActivePage"] = "Login";
        return View(new ResendVerificationViewModel());
    }

    // POST: /Account/ResendVerification or /resend-verification
    [HttpPost]
    [Route("Account/ResendVerification")]
    [Route("resend-verification")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendVerification(
        ResendVerificationViewModel model,
        CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Resend Verification Email";
        ViewData["ActivePage"] = "Login";

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(
            u => u.Email.ToLower() == normalizedEmail,
            cancellationToken);

        if (user is not null && !user.IsEmailVerified)
        {
            try
            {
                var rawToken = await IssueTokenAsync(
                    user.Id,
                    UserTokenPurposes.EmailVerification,
                    EmailVerificationTokenLifetime,
                    cancellationToken);
                var verificationUrl = BuildAccountActionUrl(nameof(VerifyEmail), new { token = rawToken });
                var htmlBody = AccountEmailTemplates.BuildEmailVerificationHtml(
                    user.Name,
                    verificationUrl,
                    EmailVerificationTokenLifetime);

                await _emailSender.SendEmailAsync(
                    user.Email,
                    AccountEmailTemplates.EmailVerificationSubject,
                    htmlBody,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Resend verification email dispatch failed ({ErrorType}).",
                    ex.GetType().Name);
            }
        }

        // Security: Always show the same generic message to prevent account enumeration
        TempData["SuccessMessage"] = "If an unverified account exists for that email address, a new verification link has been sent.";
        return RedirectToAction(nameof(ResendVerification));
    }

    // ── FORGOT / RESET PASSWORD ──────────────────────────────────────────────
    // GET: /Account/ForgotPassword or /forgot-password
    [HttpGet]
    [Route("Account/ForgotPassword")]
    [Route("forgot-password")]
    public IActionResult ForgotPassword()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        ViewData["Title"] = "Forgot Password";
        ViewData["ActivePage"] = "Login";
        return View(new ForgotPasswordViewModel());
    }

    // POST: /Account/ForgotPassword or /forgot-password
    [HttpPost]
    [Route("Account/ForgotPassword")]
    [Route("forgot-password")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordViewModel model,
        CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Forgot Password";
        ViewData["ActivePage"] = "Login";

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(
            u => u.Email.ToLower() == normalizedEmail,
            cancellationToken);

        if (user is not null)
        {
            try
            {
                var rawToken = await IssueTokenAsync(
                    user.Id,
                    UserTokenPurposes.PasswordReset,
                    PasswordResetTokenLifetime,
                    cancellationToken);
                var resetUrl = BuildAccountActionUrl(nameof(ResetPassword), new { token = rawToken });
                var htmlBody = AccountEmailTemplates.BuildPasswordResetHtml(
                    user.Name,
                    resetUrl,
                    PasswordResetTokenLifetime);

                await _emailSender.SendEmailAsync(
                    user.Email,
                    AccountEmailTemplates.PasswordResetSubject,
                    htmlBody,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Password reset email dispatch failed ({ErrorType}).",
                    ex.GetType().Name);
            }
        }

        // Security: Always show the same generic confirmation regardless of account existence
        TempData["SuccessMessage"] = "If an account with that email address exists, we have sent a password reset link. Please check your inbox.";
        return RedirectToAction(nameof(ForgotPassword));
    }

    // GET: /Account/ResetPassword or /reset-password
    [HttpGet]
    [Route("Account/ResetPassword")]
    [Route("reset-password")]
    public async Task<IActionResult> ResetPassword(
        [FromQuery] string? token,
        CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Reset Password";
        ViewData["ActivePage"] = "Login";

        var (_, errorMessage) = await ValidateResetTokenAsync(token, cancellationToken);
        if (errorMessage is not null)
        {
            return View(new ResetPasswordViewModel
            {
                IsTokenValid = false,
                TokenErrorMessage = errorMessage
            });
        }

        return View(new ResetPasswordViewModel
        {
            Token = token!.Trim(),
            IsTokenValid = true
        });
    }

    // POST: /Account/ResetPassword or /reset-password
    [HttpPost]
    [Route("Account/ResetPassword")]
    [Route("reset-password")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordViewModel model,
        CancellationToken cancellationToken = default)
    {
        ViewData["Title"] = "Reset Password";
        ViewData["ActivePage"] = "Login";

        var (userToken, errorMessage) = await ValidateResetTokenAsync(model.Token, cancellationToken);
        if (errorMessage is not null || userToken is null || userToken.User is null)
        {
            return View(new ResetPasswordViewModel
            {
                IsTokenValid = false,
                TokenErrorMessage = errorMessage ?? "This password reset link is invalid, expired, or has already been used."
            });
        }

        model.IsTokenValid = true;
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var utcNow = DateTime.UtcNow;
        userToken.User.PasswordHash = _passwordHasher.HashPassword(userToken.User, model.NewPassword);
        userToken.UsedAtUtc = utcNow;

        var otherUnusedResetTokens = await _db.UserTokens
            .Where(t => t.UserId == userToken.UserId
                && t.Purpose == UserTokenPurposes.PasswordReset
                && t.UsedAtUtc == null
                && t.Id != userToken.Id)
            .ToListAsync(cancellationToken);

        foreach (var staleToken in otherUnusedResetTokens)
        {
            staleToken.UsedAtUtc = utcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);

        TempData["SuccessMessage"] = "Your password has been reset successfully. You may now sign in with your new password.";
        return RedirectToAction(nameof(Login));
    }

    // ── TOKEN & URL HELPERS ──────────────────────────────────────────────────
    private async Task<string> IssueTokenAsync(
        int userId,
        string purpose,
        TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        var utcNow = DateTime.UtcNow;

        // Invalidate any prior unused tokens for the same user and purpose
        var activeTokens = await _db.UserTokens
            .Where(t => t.UserId == userId && t.Purpose == purpose && t.UsedAtUtc == null)
            .ToListAsync(cancellationToken);

        foreach (var existing in activeTokens)
        {
            existing.UsedAtUtc = utcNow;
        }

        var rawToken = UserToken.GenerateRawToken();
        var userToken = new UserToken
        {
            UserId = userId,
            Purpose = purpose,
            TokenHash = UserToken.ComputeTokenHash(rawToken),
            CreatedAtUtc = utcNow,
            ExpiresAtUtc = utcNow.Add(lifetime)
        };

        _db.UserTokens.Add(userToken);
        await _db.SaveChangesAsync(cancellationToken);

        return rawToken;
    }

    private async Task<(UserToken? Token, string? ErrorMessage)> ValidateResetTokenAsync(
        string? rawToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return (null, "This password reset link is invalid or incomplete. Please request a new password reset link.");
        }

        var tokenHash = UserToken.ComputeTokenHash(rawToken.Trim());
        var utcNow = DateTime.UtcNow;

        var userToken = await _db.UserTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(
                t => t.TokenHash == tokenHash && t.Purpose == UserTokenPurposes.PasswordReset,
                cancellationToken);

        if (userToken is null || userToken.User is null || userToken.UsedAtUtc is not null)
        {
            return (null, "This password reset link is invalid or has already been used. Please request a new password reset link.");
        }

        if (userToken.ExpiresAtUtc <= utcNow)
        {
            return (null, "This password reset link has expired. Please request a new password reset link.");
        }

        return (userToken, null);
    }

    private string BuildAccountActionUrl(string actionName, object routeValues)
    {
        var relativePath = Url?.Action(actionName, "Account", routeValues);
        var configuredBaseUrl = Environment.GetEnvironmentVariable("APP_BASE_URL")
            ?? _configuration["App:BaseUrl"];

        if (!string.IsNullOrWhiteSpace(configuredBaseUrl))
        {
            var trimmedBase = configuredBaseUrl.Trim().TrimEnd('/');
            if (!_environment.IsDevelopment() && trimmedBase.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                trimmedBase = "https://" + trimmedBase["http://".Length..];
            }

            if (!string.IsNullOrWhiteSpace(relativePath))
            {
                return $"{trimmedBase}{relativePath}";
            }
        }

        // Use HTTPS in production; preserve current request scheme in development
        var scheme = _environment.IsDevelopment()
            ? (Request?.Scheme ?? Uri.UriSchemeHttp)
            : Uri.UriSchemeHttps;

        var absoluteUrl = Url?.Action(actionName, "Account", routeValues, protocol: scheme);
        if (!string.IsNullOrWhiteSpace(absoluteUrl))
        {
            return absoluteUrl;
        }

        var host = Request?.Host.HasValue == true ? Request.Host.Value : "localhost";
        var tokenProp = routeValues.GetType().GetProperty("token")?.GetValue(routeValues)?.ToString();
        var query = string.IsNullOrEmpty(tokenProp) ? string.Empty : $"?token={Uri.EscapeDataString(tokenProp)}";
        return $"{scheme}://{host}/Account/{actionName}{query}";
    }

    // GET: /Account/AccessDenied or /access-denied
    [HttpGet]
    [Route("Account/AccessDenied")]
    [Route("access-denied")]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        ViewData["Title"] = "Access Denied";
        ViewData["ActivePage"] = "AccessDenied";
        return View();
    }

    // Helper: Validates that a return URL belongs to the current application
    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction("Index", "Home");
    }
}
