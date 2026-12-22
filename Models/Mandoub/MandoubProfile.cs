namespace RowadUmrahSystem.Web.Models.Mandoub;

/// <summary>
/// Profil d'un mandoub (représentant) créé par l'admin.
/// Un seul enregistrement par utilisateur mandoub.
/// </summary>
public class MandoubProfile
{
    public int Id { get; set; }

    /// <summary>Lien vers le compte ApplicationUser du mandoub.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>Code unique de parrainage (format MND-XXXX) pour les inscriptions users via QR.</summary>
    public string ReferralCode { get; set; } = string.Empty;

    public MandoubStatus Status { get; set; } = MandoubStatus.Active;

    /// <summary>Solde actuel en dinars koweitiens (3 décimales = fils).</summary>
    public decimal BalanceKwd { get; set; }

    /// <summary>Notes internes de l'admin (optionnel).</summary>
    public string? Notes { get; set; }

    /// <summary>UserId de l'admin qui a créé ce mandoub.</summary>
    public string CreatedByAdminId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum MandoubStatus
{
    Active = 1,
    Suspended = 2
}
