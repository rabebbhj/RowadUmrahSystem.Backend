namespace RowadUmrahSystem.Web.Services.Mandoub;

/// <summary>
/// Configuration du système mandoub : montants en KD et règles de retrait.
/// Toutes les valeurs sont en dinars koweitiens (3 décimales = fils).
/// </summary>
public sealed record MandoubConfig
{
    /// <summary>Crédit automatique à la création du compte mandoub par l'admin.</summary>
    public decimal RegistrationBonusKwd { get; init; } = 4m;

    /// <summary>Crédit par mo3tamer ajouté par le mandoub depuis son app.</summary>
    public decimal MoetamerAddedBonusKwd { get; init; } = 3m;

    /// <summary>Crédit pour chaque réservation payée d'un mo3tamer ajouté par le mandoub.</summary>
    public decimal BookingCommissionKwd { get; init; } = 3m;

    /// <summary>Crédit quand un user s'inscrit via le QR/lien du mandoub.</summary>
    public decimal UserReferralBonusKwd { get; init; } = 3m;

    /// <summary>Solde minimum requis pour soumettre une demande de retrait.</summary>
    public decimal MinWithdrawalKwd { get; init; } = 20m;

    /// <summary>
    /// Points bonus offerts au user qui s'inscrit via le lien/QR d'un mandoub,
    /// en plus des WelcomePoints normaux (RewardConfig.WelcomePoints).
    /// </summary>
    public int MandoubReferralWelcomePoints { get; init; } = 150;

    /// <summary>Retourne les problèmes de configuration. Liste vide = configuration valide.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (RegistrationBonusKwd < 0) problems.Add("RegistrationBonusKwd ne peut pas être négatif.");
        if (MoetamerAddedBonusKwd < 0) problems.Add("MoetamerAddedBonusKwd ne peut pas être négatif.");
        if (BookingCommissionKwd < 0) problems.Add("BookingCommissionKwd ne peut pas être négatif.");
        if (UserReferralBonusKwd < 0) problems.Add("UserReferralBonusKwd ne peut pas être négatif.");
        if (MinWithdrawalKwd <= 0) problems.Add("MinWithdrawalKwd doit être positif.");
        if (MandoubReferralWelcomePoints < 0) problems.Add("MandoubReferralWelcomePoints ne peut pas être négatif.");
        return problems;
    }
}
