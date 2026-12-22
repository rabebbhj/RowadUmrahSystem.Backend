namespace RowadUmrahSystem.Web.Models.Mandoub;

/// <summary>
/// Demande de retrait soumise par le mandoub depuis son app mobile.
/// L'admin l'approuve ou la refuse depuis le dashboard admin.
/// Minimum requis : 20 KD (vérifié dans le service, pas ici).
/// </summary>
public class WithdrawalRequest
{
    public int Id { get; set; }

    public int MandoubProfileId { get; set; }

    /// <summary>Montant demandé en KD. Doit être >= MandoubConfig.MinWithdrawalKwd.</summary>
    public decimal AmountKwd { get; set; }

    public WithdrawalMethod Method { get; set; }

    /// <summary>IBAN ou détails de paiement selon la méthode choisie.</summary>
    public string? PaymentDetails { get; set; }

    public WithdrawalStatus Status { get; set; } = WithdrawalStatus.Pending;

    /// <summary>Motif du refus ou note de l'admin.</summary>
    public string? AdminNote { get; set; }

    /// <summary>UserId de l'admin qui a traité la demande.</summary>
    public string? ProcessedByAdminId { get; set; }

    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }
}

public enum WithdrawalMethod
{
    BankTransfer = 1,
    CashAtOffice = 2
}

public enum WithdrawalStatus
{
    Pending = 1,
    Approved = 2,
    Rejected = 3
}
