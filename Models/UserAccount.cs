using System.ComponentModel.DataAnnotations;

namespace StudentEnrollment.Models;

public class UserAccount
{
    public int Id { get; set; }

    [Required]
    [StringLength(50, MinimumLength = 3)]
    public string Username { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(150)]
    public string Email { get; set; } = string.Empty;

    // Empty for users who sign in with Google
    public string? PasswordHash { get; set; }

    // Google's unique ID for the user
    [StringLength(200)]
    public string? GoogleSubject { get; set; }
}