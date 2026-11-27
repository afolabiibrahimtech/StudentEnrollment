using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StudentEnrollment.Data;
using StudentEnrollment.Models;

namespace StudentEnrollment.Controllers;

public class AccountController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly PasswordHasher<UserAccount> _passwordHasher = new();

    public AccountController(ApplicationDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult SignUp()
    {
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignUp(SignUpViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        string username = model.Username.Trim();
        string email = model.Email.Trim();

        bool usernameExists = await _context.UserAccounts
            .AnyAsync(u => u.Username == username);

        if (usernameExists)
        {
            ModelState.AddModelError(
                nameof(model.Username),
                "This username is already registered.");
            return View(model);
        }

        bool emailExists = await _context.UserAccounts
            .AnyAsync(u => u.Email == email);

        if (emailExists)
        {
            ModelState.AddModelError(
                nameof(model.Email),
                "This email address is already registered.");
            return View(model);
        }

        var user = new UserAccount
        {
            Username = username,
            Email = email
        };

        user.PasswordHash = _passwordHasher.HashPassword(
            user, model.Password);

        _context.UserAccounts.Add(user);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] =
            "Your account has been created. Please log in.";

        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(
        LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;

        if (!ModelState.IsValid)
            return View(model);

        string username = model.Username.Trim();

        var user = await _context.UserAccounts
            .FirstOrDefaultAsync(u => u.Username == username);

        // Google-only accounts have no password, so they can't log in here
        if (user == null || user.PasswordHash == null)
        {
            ModelState.AddModelError(
                string.Empty, "Invalid username or password.");
            return View(model);
        }

        var result = _passwordHasher.VerifyHashedPassword(
            user, user.PasswordHash, model.Password);

        if (result == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(
                string.Empty, "Invalid username or password.");
            return View(model);
        }

        await SignInUserAsync(user, model.RememberMe);

        if (!string.IsNullOrEmpty(returnUrl) &&
            Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToAction("Index", "Student");
    }

    // Sends the user to Google's sign-in page
    [HttpGet]
    [AllowAnonymous]
    public IActionResult GoogleLogin(string? returnUrl = null)
    {
        string? redirectUrl = Url.Action(
            nameof(GoogleCallback), new { returnUrl });

        var properties = new AuthenticationProperties
        {
            RedirectUri = redirectUrl
        };

        return Challenge(properties, GoogleDefaults.AuthenticationScheme);
    }

    // Google sends the user back here after they sign in
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GoogleCallback(string? returnUrl = null)
    {
        var result = await HttpContext.AuthenticateAsync("External");

        if (!result.Succeeded || result.Principal == null)
        {
            TempData["ErrorMessage"] = "Google sign-in failed. Please try again.";
            return RedirectToAction(nameof(Login));
        }

        string? googleId = result.Principal.FindFirstValue(ClaimTypes.NameIdentifier);
        string? email = result.Principal.FindFirstValue(ClaimTypes.Email);

        if (string.IsNullOrEmpty(googleId) || string.IsNullOrEmpty(email))
        {
            TempData["ErrorMessage"] = "Google did not return your account details.";
            return RedirectToAction(nameof(Login));
        }

        // 1. Returning Google user
        var user = await _context.UserAccounts
            .FirstOrDefaultAsync(u => u.GoogleSubject == googleId);

        if (user == null)
        {
            // 2. Existing account with the same email - link it to Google
            user = await _context.UserAccounts
                .FirstOrDefaultAsync(u => u.Email == email);

            if (user != null)
            {
                user.GoogleSubject = googleId;
            }
            else
            {
                // 3. New user - create an account with no password
                user = new UserAccount
                {
                    Username = await CreateUsernameAsync(email),
                    Email = email,
                    GoogleSubject = googleId
                };

                _context.UserAccounts.Add(user);
            }

            await _context.SaveChangesAsync();
        }

        // Remove the temporary Google cookie and sign in with our own cookie
        await HttpContext.SignOutAsync("External");
        await SignInUserAsync(user, false);

        if (!string.IsNullOrEmpty(returnUrl) &&
            Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToAction("Index", "Student");
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(
            CookieAuthenticationDefaults.AuthenticationScheme);

        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        return View();
    }

    // Creates the login cookie - used by both normal login and Google login
    private async Task SignInUserAsync(UserAccount user, bool rememberMe)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Email, user.Email)
        };

        var identity = new ClaimsIdentity(
            claims,
            CookieAuthenticationDefaults.AuthenticationScheme);

        var principal = new ClaimsPrincipal(identity);

        // Remember Me:
        // checked   -> cookie survives closing the browser, lasts 14 days
        // unchecked -> cookie is deleted when the browser closes
        var authProperties = new AuthenticationProperties
        {
            IsPersistent = rememberMe,
            ExpiresUtc = rememberMe
                ? DateTimeOffset.UtcNow.AddDays(14)
                : null
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            authProperties);
    }

    // Builds a unique username from the email, e.g. "ibrahim" or "ibrahim1"
    private async Task<string> CreateUsernameAsync(string email)
    {
        string baseName = email.Split('@')[0];

        if (baseName.Length < 3)
            baseName += "user";

        if (baseName.Length > 40)
            baseName = baseName.Substring(0, 40);

        string username = baseName;
        int number = 1;

        while (await _context.UserAccounts.AnyAsync(u => u.Username == username))
        {
            username = baseName + number;
            number++;
        }

        return username;
    }
}