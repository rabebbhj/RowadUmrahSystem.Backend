namespace RowadUmrahSystem.Web.Models.Mandoub;

/// <summary>
/// Mouvement de KD sur le compte d'un mandoub.
/// Positif = crédit, négatif = débit. L'historique complet est conservé.
/// </summary>
public class MandoubTransaction
{
    public int Id { get; set; }

    public int MandoubProfileId { get; set; }

    /// <summary>Positif = crédit, négatif = débit. En fils (3 décimales).</summary>
    public decimal Amount { get; set; }

    /// <summary>Solde après cette transaction.</summary>
    public decimal BalanceAfter { get; set; }

    public MandoubTransactionType Type { get; set; }

    /// <summary>Description lisible en arabe pour l'historique.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>UserId du mo3tamer ou du user lié à cette transaction, si applicable.</summary>
    public string? RelatedUserId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum MandoubTransactionType
{
    /// <summary>Bonus de 4 KD à la création du compte mandoub.</summary>
    RegistrationBonus = 1,

    /// <summary>Bonus de 3 KD quand le mandoub ajoute un mo3tamer.</summary>
    MoetamerAdded = 2,

    /// <summary>Bonus de 3 KD quand un user s'inscrit via le QR/lien du mandoub.</summary>
    UserReferral = 3,

    /// <summary>Débit du montant retiré après approbation admin.</summary>
    WithdrawalDebit = 4,

    /// <summary>Correction manuelle par l'admin.</summary>
    AdminAdjustment = 5,

    /// <summary>Bonus de 3 KD quand un mo3tamer ajouté par le mandoub paie une réservation (confirmé par la passerelle).</summary>
    BookingCommission = 6
}
