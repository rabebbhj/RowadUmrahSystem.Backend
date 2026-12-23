using RowadUmrahSystem.Web.Models.Mandoub;

namespace RowadUmrahSystem.Web.ViewModels.Api;

// ── Admin → Créer un mandoub ─────────────────────────────────────────────────

public record CreateMandoubRequest(
    string FullName,
    string Email,
    string Phone,
    string? Notes);

// ── Admin → Liste des mandoubin ──────────────────────────────────────────────

public record MandoubListItemDto(
    int Id,
    string UserId,
    string FullName,
    string? Email,
    string? Phone,
    string Status,
    decimal BalanceKwd,
    int MoetamerCount,
    string ReferralCode,
    DateTime CreatedAt);

// ── Admin → Détail d'un mandoub ──────────────────────────────────────────────

public record MandoubDetailDto(
    int Id,
    string UserId,
    string FullName,
    string? Email,
    string? Phone,
    string Status,
    decimal BalanceKwd,
    string ReferralCode,
    string? Notes,
    DateTime CreatedAt,
    IReadOnlyList<MandoubTransactionDto> RecentTransactions,
    IReadOnlyList<MandoubMoetamerDto> Moetamers,
    IReadOnlyList<WithdrawalListItemDto> PendingWithdrawals);

public record MandoubTransactionDto(
    int Id,
    decimal Amount,
    decimal BalanceAfter,
    string Type,
    string Description,
    DateTime CreatedAt);

public record MandoubMoetamerDto(
    string UserId,
    string FullName,
    string? Phone,
    DateTime AddedAt);

// ── Admin → Ajustement de solde ──────────────────────────────────────────────

public record AdjustBalanceRequest(
    decimal Amount,
    string Reason);

// ── Admin → Gestion des retraits ─────────────────────────────────────────────

public record WithdrawalListItemDto(
    int Id,
    int MandoubProfileId,
    string MandoubName,
    decimal AmountKwd,
    string Method,
    string? PaymentDetails,
    string Status,
    string? AdminNote,
    DateTime RequestedAt,
    DateTime? ProcessedAt);

public record RejectWithdrawalRequest(string AdminNote);

// -- Admin -> Envoyer identifiants par email
public record SendCredentialsRequest(
    string Email,
    string ReferralCode,
    string TempPassword);

// ── Mandoub (mobile) → Profil ─────────────────────────────────────────────────

public record MandoubMeDto(
    int ProfileId,
    string FullName,
    string? Email,
    string? Phone,
    decimal BalanceKwd,
    int MoetamerCount,
    string ReferralCode,
    string Status,
    bool CanWithdraw,
    decimal MinWithdrawalKwd);

// ── Mandoub (mobile) → Ajouter un mo3tamer ───────────────────────────────────

public record AddMoetamerRequest(
    string FullName,
    string Phone,
    string? Email,
    string? CivilId);

// ── Mandoub (mobile) → Soumettre une demande de retrait ──────────────────────

public record SubmitWithdrawalRequest(
    decimal AmountKwd,
    string Method,       // "BankTransfer" | "CashAtOffice"
    string? PaymentDetails);

// ── Mandoub (mobile) → Lier un user via code mandoub ─────────────────────────

public record ApplyMandoubCodeRequest(string Code);
