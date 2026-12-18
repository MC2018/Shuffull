using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Shuffull.Core.Models.Database;

/// <summary>
/// One account link made through the OAuth server (<c>/oauth/authorize</c> and <c>/oauth/token</c>, Shuffull#157): the
/// Alexa skill's long-lived refresh token for one user. Access tokens are ordinary short-lived JWTs and aren't stored.
///
/// <para>Only the SHA-256 of the refresh token is kept, so a leaked table can't be replayed. A grant stops working
/// when the user changes their password (<see cref="SecurityStamp"/> no longer matches theirs), the same rule that
/// signs out the app's tokens, and the next refresh after 180 days unused deletes it. Deleting the row revokes the
/// link; the skill then asks the user to link again. There is no unlink control for users yet (Shuffull#158).</para>
/// </summary>
[Index(nameof(UserId))]
[Index(nameof(RefreshTokenHash), IsUnique = true)]
public class OAuthGrant
{
    public const int MaxClientIdLength = 100;

    [Key]
    public string OAuthGrantId { get; set; }

    [Required]
    public string UserId { get; set; }

    /// <summary>The configured client the grant was made for (<c>OAuth:Clients</c>); only it may refresh.</summary>
    [Required, MaxLength(MaxClientIdLength)]
    public string ClientId { get; set; }

    /// <summary>Lower-case hex SHA-256 of the refresh token.</summary>
    [Required, MaxLength(64)]
    public string RefreshTokenHash { get; set; }

    /// <summary>The user's <see cref="User.SecurityStamp"/> when the grant was made (null if theirs was null).</summary>
    public string? SecurityStamp { get; set; }

    [Required]
    public DateTime CreatedAt { get; set; }

    /// <summary>The last time the refresh token was exchanged; shows whether a link is still in use.</summary>
    [Required]
    public DateTime LastUsedAt { get; set; }

    public User User { get; set; }
}
